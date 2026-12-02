// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    internal static class AssimpAnimationClips
    {
        // Assimp interpolation enum: step=0, linear=1, spherical linear=2.
        const int Step = 0;
        const int Linear = 1;
        const int Spherical = 2;

        internal static AnimationClip Build(AssimpNative.AnimationData data, string name,
            GameObject root, GameObject[] nodes, Matrix4x4[] sourceMatrices,
            Matrix4x4 basis, float units, Dictionary<int, List<SkinnedMeshRenderer>> renderers,
            AssimpModelAnimation.Deformation[] deformations, List<string> warnings)
        {
            double rate = data.TicksPerSecond;
            if (rate == 0)
            {
                rate = 25; warnings.Add($"Animation '{name}' has no tick rate; using Assimp's conventional 25 ticks/second");
            }
            if (!(rate > 0) || double.IsInfinity(rate) || data.Duration < 0 ||
                double.IsNaN(data.Duration) || double.IsInfinity(data.Duration))
                throw new InvalidDataException($"Invalid FBX animation timing in '{name}'");
            var clip = new AnimationClip { name = name, legacy = true, frameRate = 60 };
            try
            {
                var paths = nodes.Select(n => Path(root.transform, n.transform)).ToArray();
                if (paths.Distinct().Count() != paths.Length)
                    throw new InvalidDataException("FBX animation hierarchy has duplicate Unity binding paths");
                foreach (var channel in data.Nodes)
                {
                    if (channel.Info.Node < 0 || channel.Info.Node >= nodes.Length)
                        throw new InvalidDataException("Invalid FBX animation node");
                    // Nonconstant extrapolation requires explicit support; never
                    // silently reinterpret repeat/linear as clamped curves.
                    if (channel.Info.PreState > 1 || channel.Info.PostState > 1)
                        throw new InvalidDataException($"Unsupported FBX animation pre/post behavior on '{paths[channel.Info.Node]}'");
                    int node = channel.Info.Node;
                    Decompose(sourceMatrices[node], out var position, out var rotation, out var scale);
                    VectorCurves(clip, paths[node], "localPosition", channel.Positions, position,
                        v => basis.MultiplyVector(v) * units, rate, data.Duration, channel.Info);
                    VectorCurves(clip, paths[node], "localScale", channel.Scales, scale,
                        v => new Vector3(Vector3.Dot(Abs(basis.GetRow(0)), v), Vector3.Dot(Abs(basis.GetRow(1)), v),
                            Vector3.Dot(Abs(basis.GetRow(2)), v)), rate, data.Duration, channel.Info);
                    RotationCurves(clip, paths[node], channel.Rotations, rotation, basis, rate, data.Duration, channel.Info);
                }
                foreach (var channel in data.Morphs)
                {
                    var matches = channel.MeshIndices ?? Enumerable.Range(0, deformations.Length)
                        .Where(i => deformations[i].MeshName == channel.MeshName).ToArray();
                    if (matches.Length == 0) throw new InvalidDataException($"Missing FBX morph mesh '{channel.MeshName}'");
                    foreach (int mesh in matches)
                    {
                        if (mesh < 0 || mesh >= deformations.Length) throw new InvalidDataException("Invalid FBX morph mesh index");
                        if (!renderers.TryGetValue(mesh, out var targets) || deformations[mesh].Defaults.Length == 0)
                            throw new InvalidDataException($"FBX morph channel has no blend shapes on '{channel.MeshName}'");
                        var keys = MorphCurves(channel, deformations[mesh].Defaults, rate, data.Duration);
                        foreach (var renderer in targets)
                        {
                            string path = Path(root.transform, renderer.transform);
                            for (int target = 0; target < keys.Length; ++target)
                                clip.SetCurve(path, typeof(SkinnedMeshRenderer), $"blendShape.{renderer.sharedMesh.GetBlendShapeName(target)}", keys[target]);
                        }
                    }
                }
                clip.EnsureQuaternionContinuity();
                return clip;
            }
            catch { UnityEngine.Object.DestroyImmediate(clip); throw; }
        }

        static Vector3 Abs(Vector4 value) => new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        internal static void Decompose(Matrix4x4 matrix, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            position = matrix.GetColumn(3);
            scale = new Vector3(matrix.GetColumn(0).magnitude, matrix.GetColumn(1).magnitude, matrix.GetColumn(2).magnitude);
            if (matrix.determinant < 0) scale.x = -scale.x;
            rotation = Mathf.Abs(scale.x * scale.y * scale.z) > 1e-10f
                ? Quaternion.LookRotation(matrix.GetColumn(2) / scale.z, matrix.GetColumn(1) / scale.y) : Quaternion.identity;
        }
        internal static string Path(Transform root, Transform target)
        {
            var names = new List<string>();
            while (target != root)
            {
                if (target == null) throw new InvalidDataException("FBX animation target is outside the model");
                if (target.name.Contains("/")) throw new InvalidDataException("FBX animation node name contains a Unity path separator");
                names.Add(target.name); target = target.parent;
            }
            names.Reverse(); return string.Join("/", names);
        }
        static void ValidateKeys(AssimpNative.TransformKey[] keys, bool quaternion)
        {
            double previous = double.NegativeInfinity;
            foreach (var key in keys)
            {
                if (double.IsNaN(key.Time) || double.IsInfinity(key.Time) || key.Time <= previous ||
                    !Finite(key.X) || !Finite(key.Y) || !Finite(key.Z) || (quaternion && !Finite(key.W)))
                    throw new InvalidDataException("Invalid or unordered FBX animation keys");
                if (key.Interpolation != Step && key.Interpolation != Linear && !(quaternion && key.Interpolation == Spherical))
                    throw new InvalidDataException($"Unsupported FBX curve interpolation {key.Interpolation}");
                previous = key.Time;
            }
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static float Seconds(double ticks, double rate)
        {
            double seconds = ticks / rate;
            if (seconds < -float.MaxValue || seconds > float.MaxValue) throw new InvalidDataException("FBX key time exceeds Unity range");
            return (float)seconds;
        }
        static AnimationCurve Curve(List<(float time, float value, bool step)> source)
        {
            var keys = new Keyframe[source.Count];
            for (int i = 0; i < keys.Length; ++i)
            {
                var item = source[i];
                if (i > 0 && item.time <= source[i - 1].time)
                    throw new InvalidDataException("FBX key times collapse at Unity float precision");
                float incoming = i == 0 ? 0 : (item.value - source[i - 1].value) / (item.time - source[i - 1].time);
                float outgoing = i + 1 == source.Count ? 0 : (source[i + 1].value - item.value) / (source[i + 1].time - item.time);
                keys[i] = new Keyframe(item.time, item.value, incoming, item.step ? float.PositiveInfinity : outgoing);
            }
            return new AnimationCurve(keys);
        }
        static void CheckBoundary(AssimpNative.TransformKey[] keys, double duration, AssimpNative.NodeChannelInfo behavior)
        {
            if (keys.Length == 0) return;
            if ((keys[0].Time > 0 && behavior.PreState == 0) || (keys[keys.Length - 1].Time < duration && behavior.PostState == 0))
                throw new InvalidDataException("FBX default-pose extrapolation outside keyed range requires explicit support");
        }
        static void VectorCurves(AnimationClip clip, string path, string property,
            AssimpNative.TransformKey[] keys, Vector3 fallback, Func<Vector3, Vector3> convert,
            double rate, double duration, AssimpNative.NodeChannelInfo behavior)
        {
            ValidateKeys(keys, false); CheckBoundary(keys, duration, behavior);
            var values = new List<(float time, Vector3 value, bool step)>();
            if (keys.Length == 0) values.Add((0, convert(fallback), false));
            else foreach (var key in keys) values.Add((Seconds(key.Time, rate), convert(new Vector3(key.X, key.Y, key.Z)), key.Interpolation == Step));
            if (values[0].time > 0) values.Insert(0, (0, values[0].value, false));
            float end = Seconds(duration, rate);
            if (values[values.Count - 1].time < end) values.Add((end, values[values.Count - 1].value, false));
            for (int axis = 0; axis < 3; ++axis)
                clip.SetCurve(path, typeof(Transform), $"{property}.{"xyz"[axis]}",
                    Curve(values.Select(v => (v.time, v.value[axis], v.step)).ToList()));
        }
        static void RotationCurves(AnimationClip clip, string path, AssimpNative.TransformKey[] keys,
            Quaternion fallback, Matrix4x4 basis, double rate, double duration, AssimpNative.NodeChannelInfo behavior)
        {
            ValidateKeys(keys, true); CheckBoundary(keys, duration, behavior);
            var values = new List<(float time, Quaternion value, bool step)>();
            Quaternion Read(AssimpNative.TransformKey key)
            {
                var q = new Quaternion(key.X, key.Y, key.Z, key.W);
                if (Quaternion.Dot(q, q) < 1e-12f) throw new InvalidDataException("Invalid zero FBX quaternion");
                return q.normalized;
            }
            void Add(double time, Quaternion value, bool step)
            {
                var converted = AssimpModelAnimation.ConvertRotation(value, basis);
                if (values.Count > 0 && Quaternion.Dot(values[values.Count - 1].value, converted) < 0)
                    converted = new Quaternion(-converted.x, -converted.y, -converted.z, -converted.w);
                values.Add((Seconds(time, rate), converted, step));
            }
            if (keys.Length == 0) Add(0, fallback, false);
            for (int i = 0; i < keys.Length; ++i)
            {
                Add(keys[i].Time, Read(keys[i]), keys[i].Interpolation == Step);
                if (i + 1 == keys.Length || keys[i].Interpolation == Step) continue;
                // Legacy quaternion curves interpolate components. Sample the
                // source slerp so between-key motion is preserved to 60 Hz.
                double steps = Math.Ceiling((keys[i + 1].Time - keys[i].Time) / rate * 60);
                if (steps > 1000000) throw new InvalidDataException("FBX rotation segment exceeds sampling limit");
                for (int j = 1; j < steps; ++j)
                {
                    float fraction = (float)(j / steps);
                    Add(keys[i].Time + (keys[i + 1].Time - keys[i].Time) * j / steps,
                        Quaternion.SlerpUnclamped(Read(keys[i]), Read(keys[i + 1]), fraction), false);
                }
            }
            if (values[0].time > 0) values.Insert(0, (0, values[0].value, false));
            float end = Seconds(duration, rate);
            if (values[values.Count - 1].time < end) values.Add((end, values[values.Count - 1].value, false));
            for (int axis = 0; axis < 4; ++axis)
                clip.SetCurve(path, typeof(Transform), $"localRotation.{"xyzw"[axis]}",
                    Curve(values.Select(v => (v.time, v.value[axis], v.step)).ToList()));
        }
        static AnimationCurve[] MorphCurves(AssimpNative.MorphChannelData channel, float[] defaults, double rate, double duration)
        {
            var values = defaults.Select(_ => new List<(float time, float value, bool step)>()).ToArray();
            double previous = double.NegativeInfinity;
            foreach (var key in channel.Keys)
            {
                if (key.Time <= previous || double.IsNaN(key.Time) || double.IsInfinity(key.Time) || key.Targets.Length != key.Weights.Length)
                    throw new InvalidDataException("Invalid FBX morph keys");
                // Sparse target lists mean zero contribution, not carry-forward.
                var weights = new float[defaults.Length]; var seen = new HashSet<int>();
                for (int i = 0; i < key.Targets.Length; ++i)
                {
                    int target = key.Targets[i];
                    if (target < 0 || target >= weights.Length || !seen.Add(target) ||
                        double.IsNaN(key.Weights[i]) || double.IsInfinity(key.Weights[i]) || Math.Abs(key.Weights[i]) > float.MaxValue / 100)
                        throw new InvalidDataException("Invalid FBX morph target/weight");
                    weights[target] = (float)(key.Weights[i] * 100);
                }
                for (int i = 0; i < weights.Length; ++i) values[i].Add((Seconds(key.Time, rate), weights[i], false));
                previous = key.Time;
            }
            for (int i = 0; i < values.Length; ++i)
            {
                var list = values[i];
                if (list.Count == 0) list.Add((0, defaults[i], false));
                else if (list[0].time > 0) list.Insert(0, (0, list[0].value, false));
                float end = Seconds(duration, rate);
                if (list[list.Count - 1].time < end) list.Add((end, list[list.Count - 1].value, false));
            }
            return values.Select(Curve).ToArray();
        }
    }
}
