// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    /// Finger angles in degrees. Blending interpolates joint angles, so every
    /// intermediate shape is a valid hand rather than a cross-fade of positions.
    public sealed class SyntheticHandShape
    {
        // Per finger (index, middle, ring, little): spread, proximal, intermediate, distal flexion.
        // Thumb (offset 16): abduction, metacarpal flexion, proximal flexion, distal flexion.
        internal const int kThumb = 16;
        internal const int kCount = 20;
        internal readonly float[] Values = new float[kCount];

        public SyntheticHandShape Clone()
        {
            var copy = new SyntheticHandShape();
            Array.Copy(Values, copy.Values, kCount);
            return copy;
        }

        public float MaxDifference(SyntheticHandShape other)
        {
            float result = 0;
            for (int i = 0; i < kCount; ++i) { result = Mathf.Max(result, Mathf.Abs(Values[i] - other.Values[i])); }
            return result;
        }

        public static SyntheticHandShape Lerp(SyntheticHandShape a, SyntheticHandShape b, float t)
        {
            var result = new SyntheticHandShape();
            for (int i = 0; i < kCount; ++i) { result.Values[i] = Mathf.Lerp(a.Values[i], b.Values[i], t); }
            return result;
        }

        internal static SyntheticHandShape Fingers(float[] index, float[] middle, float[] ring, float[] little, float[] thumb)
        {
            var shape = new SyntheticHandShape();
            var parts = new[] { index, middle, ring, little, thumb };
            for (int part = 0; part < parts.Length; ++part)
                Array.Copy(parts[part], 0, shape.Values, part * 4, 4);
            return shape;
        }
    }

    /// Procedural hand skeleton in the XR Hands joint convention: metres, relative to the
    /// wrist, +Z towards the fingertips and +Y out of the back of the hand. It is authored
    /// as a right hand and mirrored for the left.
    public static class SyntheticHandModel
    {
        public const int kJointCount = 26;
        public static readonly string[] GestureNames = { "open", "point", "pinch", "fist" };

        // Joint indices follow XRHandJointID.ToIndex().
        internal const int kWrist = 0, kPalm = 1, kThumbTip = 5, kIndexProximal = 7, kIndexIntermediate = 8, kIndexDistal = 9, kIndexTip = 10;
        private const int kMiddleProximal = 12, kMiddleIntermediate = 13, kMiddleDistal = 14;

        private static readonly Vector3 kPalmPosition = new Vector3(-0.004f, -0.002f, 0.045f);
        private static readonly Vector3[] kMetacarpal =
        {
            new Vector3(-0.010f, 0.000f, 0.012f), new Vector3(0.000f, 0.000f, 0.012f),
            new Vector3(0.010f, -0.002f, 0.012f), new Vector3(0.018f, -0.004f, 0.012f)
        };
        private static readonly Vector3[] kKnuckle =
        {
            new Vector3(-0.024f, 0.004f, 0.086f), new Vector3(-0.004f, 0.006f, 0.090f),
            new Vector3(0.015f, 0.003f, 0.084f), new Vector3(0.032f, -0.002f, 0.073f)
        };
        private static readonly float[][] kBones =
        {
            new[] { 0.040f, 0.024f, 0.022f }, new[] { 0.045f, 0.028f, 0.024f },
            new[] { 0.042f, 0.027f, 0.023f }, new[] { 0.033f, 0.019f, 0.021f }
        };
        // Positive spread moves a finger away from the middle finger.
        private static readonly float[] kSpreadSign = { -1, 0, 1, 1 };
        private static readonly Vector3 kThumbBase = new Vector3(-0.022f, -0.012f, 0.030f);
        private static readonly float[] kThumbBones = { 0.046f, 0.034f, 0.030f };
        // Positive thumb flexion turns the thumb across the palm, towards the little finger.
        private static readonly Quaternion kThumbFrame = ThumbFrame();

        private static readonly float[] kOpenThumb = { 0, 0, 10, 10 };
        private static readonly float[] kThumbMinimum = { -40, -15, 0, 0 };
        private static readonly float[] kThumbMaximum = { 50, 60, 70, 80 };
        private static readonly float[] kFistFlexion = { 240, 245, 248, 245 };

        private static Dictionary<string, SyntheticHandShape> s_Gestures;

        public static Vector3 PalmPosition(bool right) =>
            right ? kPalmPosition : new Vector3(-kPalmPosition.x, kPalmPosition.y, kPalmPosition.z);

        private static Quaternion ThumbFrame()
        {
            Vector3 forward = new Vector3(-0.50f, -0.30f, 0.81f).normalized;
            Vector3 up = Vector3.ProjectOnPlane(new Vector3(-0.70f, 0.70f, 0), forward).normalized;
            return Quaternion.LookRotation(forward, up);
        }

        public static SyntheticHandShape Gesture(string name)
        {
            if (s_Gestures == null) { s_Gestures = BuildGestures(); }
            if (name == null || !s_Gestures.TryGetValue(name, out var shape))
                throw new ArgumentException($"gesture must be one of {string.Join(", ", GestureNames)}.");
            return shape.Clone();
        }

        private static Dictionary<string, SyntheticHandShape> BuildGestures()
        {
            var open = SyntheticHandShape.Fingers(
                new float[] { 4, 8, 10, 6 }, new float[] { 0, 8, 10, 6 },
                new float[] { 3, 10, 12, 6 }, new float[] { 6, 12, 14, 8 }, kOpenThumb);
            var pinch = SyntheticHandShape.Fingers(
                new float[] { 0, 35, 45, 25 }, new float[] { 0, 30, 40, 20 },
                new float[] { 0, 35, 45, 25 }, new float[] { 2, 40, 45, 25 }, kOpenThumb);
            var point = SyntheticHandShape.Fingers(
                new float[] { 0, 4, 4, 3 }, new float[] { 0, 85, 100, 60 },
                new float[] { 0, 88, 100, 60 }, new float[] { 0, 90, 95, 60 }, kOpenThumb);
            var fist = SyntheticHandShape.Fingers(
                new float[] { 0, 80, 100, 60 }, new float[] { 0, 85, 100, 60 },
                new float[] { 0, 88, 100, 60 }, new float[] { 0, 90, 95, 60 }, kOpenThumb);

            // The thumb pad meets the index pad, inside the pinch's minimum distance.
            SolveThumb(pinch, j => j[kIndexTip].position + j[kIndexTip].rotation * new Vector3(0, -0.008f, 0));
            // The thumb rests over the curled middle finger, away from the index tip.
            Vector3 OverMiddle(Pose[] j) => (j[kMiddleIntermediate].position + j[kMiddleDistal].position) * 0.5f +
                j[kMiddleIntermediate].rotation * new Vector3(0, 0.011f, 0);
            SolveThumb(point, OverMiddle);
            SolveThumb(fist, OverMiddle);

            return new Dictionary<string, SyntheticHandShape>
            {
                { "open", open }, { "point", point }, { "pinch", pinch }, { "fist", fist }
            };
        }

        // Deterministic coordinate descent over the four thumb angles.
        private static void SolveThumb(SyntheticHandShape shape, Func<Pose[], Vector3> target)
        {
            var joints = new Pose[kJointCount];
            float Cost()
            {
                Joints(shape, true, joints);
                float regularisation = 0;
                for (int i = 0; i < 4; ++i)
                {
                    float delta = shape.Values[SyntheticHandShape.kThumb + i] - kOpenThumb[i];
                    regularisation += delta * delta;
                }
                return (joints[kThumbTip].position - target(joints)).sqrMagnitude + 1e-9f * regularisation;
            }
            float best = Cost();
            float step = 8;
            for (int iteration = 0; iteration < 4000 && step > 0.02f; ++iteration)
            {
                bool improved = false;
                for (int i = 0; i < 4; ++i)
                {
                    int index = SyntheticHandShape.kThumb + i;
                    foreach (float direction in new[] { 1f, -1f })
                    {
                        float previous = shape.Values[index];
                        shape.Values[index] = Mathf.Clamp(previous + direction * step, kThumbMinimum[i], kThumbMaximum[i]);
                        float cost = Cost();
                        if (cost < best) { best = cost; improved = true; break; }
                        shape.Values[index] = previous;
                    }
                }
                if (!improved) { step *= 0.5f; }
            }
        }

        /// Fills 26 joint poses in wrist space (metres).
        public static void Joints(SyntheticHandShape shape, bool right, Pose[] joints)
        {
            float[] v = shape.Values;
            joints[kWrist] = new Pose(Vector3.zero, Quaternion.identity);
            joints[kPalm] = new Pose(kPalmPosition, Quaternion.identity);

            int t = SyntheticHandShape.kThumb;
            Quaternion rotation = kThumbFrame * Quaternion.AngleAxis(v[t], Vector3.up) * Quaternion.AngleAxis(v[t + 1], Vector3.right);
            Vector3 position = kThumbBase;
            joints[2] = new Pose(position, rotation);
            for (int bone = 0; bone < 3; ++bone)
            {
                position += rotation * Vector3.forward * kThumbBones[bone];
                if (bone < 2) { rotation *= Quaternion.AngleAxis(v[t + 2 + bone], Vector3.right); }
                joints[3 + bone] = new Pose(position, rotation);
            }

            for (int finger = 0; finger < 4; ++finger)
            {
                int first = 6 + finger * 5;
                int o = finger * 4;
                Quaternion metacarpal = Quaternion.LookRotation(kKnuckle[finger] - kMetacarpal[finger], Vector3.up);
                joints[first] = new Pose(kMetacarpal[finger], metacarpal);
                rotation = metacarpal * Quaternion.AngleAxis(v[o] * kSpreadSign[finger], Vector3.up) *
                    Quaternion.AngleAxis(v[o + 1], Vector3.right);
                position = kKnuckle[finger];
                joints[first + 1] = new Pose(position, rotation);
                for (int bone = 0; bone < 3; ++bone)
                {
                    position += rotation * Vector3.forward * kBones[finger][bone];
                    if (bone < 2) { rotation *= Quaternion.AngleAxis(v[o + 2 + bone], Vector3.right); }
                    joints[first + 2 + bone] = new Pose(position, rotation);
                }
            }

            if (right) { return; }
            // Reflect across the wrist's YZ plane. Mirroring a rotation negates its Y and Z terms.
            for (int i = 0; i < kJointCount; ++i)
            {
                Vector3 p = joints[i].position;
                Quaternion q = joints[i].rotation;
                joints[i] = new Pose(new Vector3(-p.x, p.y, p.z), new Quaternion(q.x, -q.y, -q.z, q.w));
            }
        }

        /// Blends two shapes. With clearThumb, the thumb opens away from the palm during the
        /// blend, so a change between two non-pinch gestures never sweeps the thumb tip past
        /// the index tip and registers as a pinch.
        public static SyntheticHandShape Blend(SyntheticHandShape from, SyntheticHandShape to, float t, bool clearThumb)
        {
            var shape = SyntheticHandShape.Lerp(from, to, t);
            if (!clearThumb) { return shape; }
            float lift = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t));
            int thumb = SyntheticHandShape.kThumb;
            for (int i = 1; i < 4; ++i)
                shape.Values[thumb + i] = Mathf.Max(kThumbMinimum[i], shape.Values[thumb + i] - kThumbClearance[i] * lift);
            return shape;
        }
        private static readonly float[] kThumbClearance = { 0, 30, 30, 30 };

        /// Same mapping as XR Hands' pinch shape with the Quest 2 defaults (1 cm to 4.5 cm).
        public static float PinchValue(Pose[] joints)
        {
            float distance = Vector3.Distance(joints[kIndexTip].position, joints[kThumbTip].position);
            return 1 - Mathf.Clamp01((distance - 0.01f) / (0.045f - 0.01f));
        }

        public static float PinchValue(SyntheticHandShape shape)
        {
            var joints = new Pose[kJointCount];
            Joints(shape, true, joints);
            return PinchValue(joints);
        }

        /// Grasp follows overall finger flexion, reaching 1 at the fist.
        public static float GraspValue(SyntheticHandShape shape)
        {
            float sum = 0;
            for (int finger = 0; finger < 4; ++finger)
            {
                int o = finger * 4;
                sum += Mathf.Clamp01((shape.Values[o + 1] + shape.Values[o + 2] + shape.Values[o + 3]) / kFistFlexion[finger]);
            }
            return Mathf.InverseLerp(0.25f, 0.9f, sum / 4);
        }

        /// The bridge's brush point: the index distal joint extended along the distal bone.
        public static Vector3 BrushPoint(Pose[] joints)
        {
            Vector3 distal = joints[kIndexDistal].position;
            Vector3 direction = (distal - joints[kIndexIntermediate].position).normalized;
            return distal + direction * Vector3.Distance(joints[kIndexTip].position, distal);
        }

        /// The bridge's grab anchor: midway from the wrist to the middle knuckle.
        public static Vector3 GrabCenter(Pose[] joints) =>
            Vector3.Lerp(joints[kWrist].position, joints[kMiddleProximal].position, 0.5f);

        /// Replicates XR Hands' full-curl calculation with its Quest 2 defaults so the
        /// gesture table can be checked against the bridge's fist rule without a headset.
        public static float FullCurl(Pose[] joints, int finger)
        {
            // Thumb, index, middle, ring, little: {min1, max1, min2, max2, min3, max3}.
            float[][] limits =
            {
                new[] { 132f, 162f, 129f, 180f, -1f, -1f }, new[] { 102f, 180f, 90f, 174f, 120f, 180f },
                new[] { 92f, 180f, 90f, 174f, 116f, 180f }, new[] { 90f, 180f, 90f, 174f, 112f, 180f },
                new[] { 90f, 180f, 90f, 164f, 116f, 180f }
            };
            int first = finger == 0 ? 2 : 1 + finger * 5;
            float[] l = limits[finger];
            float total = (Bend(joints, first) - l[0]) / (l[1] - l[0]) + (Bend(joints, first + 1) - l[2]) / (l[3] - l[2]);
            float divisor = 2;
            if (finger != 0)
            {
                total += (Bend(joints, first + 2) - l[4]) / (l[5] - l[4]);
                divisor = 3;
            }
            return 1 - Mathf.Clamp01(total / divisor);
        }

        private static float Bend(Pose[] joints, int before)
        {
            Vector3 p0 = joints[before].position, p1 = joints[before + 1].position, p2 = joints[before + 2].position;
            Vector3 to0 = (p0 - p1).normalized, to2 = (p2 - p1).normalized;
            if (Vector3.Dot(joints[before + 1].rotation * Vector3.right, Vector3.Cross(-to0, to2)) < 0) { return 180; }
            return Mathf.Acos(Mathf.Clamp(Vector3.Dot(to0, to2), -1, 1)) * Mathf.Rad2Deg;
        }

        /// Logs each gesture's derived values and rejects a table the bridge would misread.
        public static void Validate()
        {
            var joints = new Pose[kJointCount];
            foreach (string name in GestureNames)
            {
                var shape = Gesture(name);
                Joints(shape, true, joints);
                float pinch = PinchValue(joints);
                float grasp = GraspValue(shape);
                var curls = new float[5];
                for (int finger = 0; finger < 5; ++finger) { curls[finger] = FullCurl(joints, finger); }
                Debug.Log($"[SyntheticHands] {name}: pinch={pinch:F2} grasp={grasp:F2} " +
                    $"curl={string.Join(",", Array.ConvertAll(curls, c => c.ToString("F2")))}");
                if (name == "pinch" && pinch < 0.95f)
                    throw new InvalidOperationException($"The pinch gesture only reaches pinch {pinch:F2}.");
                if (name != "pinch" && pinch > 0.45f)
                    throw new InvalidOperationException($"The {name} gesture reads as pinch {pinch:F2}.");
                if (name == "fist" && (curls[0] < 0.10f || curls[1] < 0.80f || curls[2] < 0.80f || curls[3] < 0.80f || curls[4] < 0.75f))
                    throw new InvalidOperationException("The fist gesture does not satisfy the bridge's fist curl rule.");
            }
            // A transition between two non-pinch gestures must not pass through a pinch.
            foreach (string from in GestureNames)
                foreach (string to in GestureNames)
                {
                    if (from == "pinch" || to == "pinch" || string.CompareOrdinal(from, to) >= 0) { continue; }
                    float peak = 0;
                    for (int i = 0; i <= 20; ++i)
                    {
                        Joints(Blend(Gesture(from), Gesture(to), i / 20f, true), true, joints);
                        peak = Mathf.Max(peak, PinchValue(joints));
                    }
                    if (peak > 0.5f) { Debug.LogWarning($"[SyntheticHands] {from}->{to} passes pinch {peak:F2}."); }
                }
        }
    }
}
