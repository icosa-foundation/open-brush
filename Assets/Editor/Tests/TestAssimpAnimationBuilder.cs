// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestAssimpAnimationBuilder
    {
        static readonly Assembly Runtime = typeof(Model).Assembly;
        static Type Native(string name) => Runtime.GetType($"TiltBrush.AssimpNative+{name}", true);
        static object Record(string name, params (string name, object value)[] fields)
        {
            object value = Activator.CreateInstance(Native(name));
            foreach (var field in fields) Native(name).GetField(field.name).SetValue(value, field.value);
            return value;
        }
        static object Invoke(string type, string method, params object[] args) =>
            Runtime.GetType($"TiltBrush.{type}", true).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
        static Array Keys(params object[] keys)
        {
            var array = Array.CreateInstance(Native("TransformKey"), keys.Length);
            for (int i = 0; i < keys.Length; ++i) array.SetValue(keys[i], i);
            return array;
        }
        static object Key(double time, float x, float y, float z, float w = 0, int interpolation = 1) =>
            Record("TransformKey", ("Time", time), ("X", x), ("Y", y), ("Z", z), ("W", w), ("Interpolation", interpolation));
        static object Behavior() => Record("NodeChannelInfo", ("PreState", 1), ("PostState", 1));

        [Test]
        public void MorphReplacementValuesBecomeConvertedDeltas()
        {
            var basis = Matrix4x4.Scale(new Vector3(-1, 1, 1));
            var deltas = (Vector3[])Invoke("AssimpModelAnimation", "Deltas", new float[] { 2, 4, 6 },
                new[] { new Vector3(-10, 20, 30) }, basis, 10f);
            Assert.AreEqual(new Vector3(-10, 20, 30), deltas[0]);
            Assert.IsNull(Invoke("AssimpModelAnimation", "Deltas", null, new Vector3[1], basis, 10f),
                "A missing replacement attribute must inherit its base value");
        }
        [Test]
        public void QuaternionBasisRoundTripPreservesComponentsNearGimbalLock()
        {
            var original = new Quaternion(-0.50133f, -0.49867f, -0.49867f, 0.50133f).normalized;
            var basis = Matrix4x4.zero; basis.m01 = -1; basis.m12 = 1; basis.m20 = 1; basis.m33 = 1;
            var converted = (Quaternion)Invoke("AssimpModelAnimation", "ConvertRotation", original, basis);
            var restored = (Quaternion)Invoke("AssimpModelAnimation", "ConvertRotation", converted, basis.inverse);
            Assert.AreEqual(original.x, restored.x); Assert.AreEqual(original.y, restored.y);
            Assert.AreEqual(original.z, restored.z); Assert.AreEqual(original.w, restored.w);
            var expected = basis * Matrix4x4.Rotate(original) * basis.inverse;
            var actual = Matrix4x4.Rotate(converted);
            for (int i = 0; i < 16; ++i) Assert.That(Mathf.Abs(expected[i] - actual[i]), Is.LessThan(1e-6f));
        }

        [Test]
        public void VectorCurvesPreserveLinearAndSteppedMotion()
        {
            var root = new GameObject("root");
            var target = new GameObject("target"); target.transform.SetParent(root.transform, false);
            var linear = new AnimationClip { legacy = true };
            var stepped = new AnimationClip { legacy = true };
            try
            {
                Func<Vector3, Vector3> conversion = v => new Vector3(-v.x, v.z, v.y) * 10;
                foreach (bool step in new[] { false, true })
                {
                    var clip = step ? stepped : linear;
                    var keys = Keys(Key(0, 0, 0, 0, interpolation: step ? 0 : 1), Key(24, 1, 2, 3));
                    Invoke("AssimpAnimationClips", "VectorCurves", clip, "target", "localPosition", keys,
                        Vector3.zero, conversion, 24.0, 24.0, Behavior());
                    clip.SampleAnimation(root, 0.5f);
                    Assert.That(Vector3.Distance(target.transform.localPosition,
                        step ? Vector3.zero : new Vector3(-5, 15, 10)), Is.LessThan(0.0001f));
                    clip.SampleAnimation(root, 1);
                    Assert.That(Vector3.Distance(target.transform.localPosition, new Vector3(-10, 30, 20)), Is.LessThan(0.0001f));
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(linear); UnityEngine.Object.DestroyImmediate(stepped);
            }
        }

        [Test]
        public void RotationCurvesFollowSlerpAcrossReflectedBasisBetweenKeys()
        {
            var root = new GameObject("root");
            var target = new GameObject("target"); target.transform.SetParent(root.transform, false);
            var clip = new AnimationClip { legacy = true };
            try
            {
                var end = Quaternion.AngleAxis(170, new Vector3(1, 2, 3).normalized);
                var basis = Matrix4x4.Scale(new Vector3(-1, 1, 1));
                Invoke("AssimpAnimationClips", "RotationCurves", clip, "target",
                    Keys(Key(0, 0, 0, 0, 1), Key(24, end.x, end.y, end.z, end.w)),
                    Quaternion.identity, basis, 24.0, 24.0, Behavior());
                foreach (float time in new[] { 0.007f, 0.333f, 0.678f, 0.999f })
                {
                    clip.SampleAnimation(root, time);
                    var expected = (basis * Matrix4x4.Rotate(Quaternion.Slerp(Quaternion.identity, end, time)) * basis.inverse).rotation;
                    Assert.That(Quaternion.Angle(expected, target.transform.localRotation), Is.LessThan(0.06f));
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(clip); }
        }

        [Test]
        public void SkinConversionPreservesBindSpaceAndUnweightedVertices()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up } };
            try
            {
                var weights = Array.CreateInstance(Native("VertexWeight"), 1);
                weights.SetValue(Record("VertexWeight", ("Vertex", 0), ("Weight", 0.5f)), 0);
                var bones = Array.CreateInstance(Native("BoneData"), 1);
                var bind = Matrix4x4.Translate(new Vector3(1, 2, 3));
                var rows = new float[16];
                for (int r = 0; r < 4; ++r) for (int c = 0; c < 4; ++c) rows[r * 4 + c] = bind[r, c];
                bones.SetValue(Record("BoneData", ("Node", 0), ("InverseBind", rows), ("Weights", weights)), 0);
                var basis = Matrix4x4.Scale(new Vector3(-1, 1, 1));
                Invoke("AssimpModelAnimation", "SetSkin", mesh, bones, basis, 10f);
                Assert.AreEqual(new Vector3(-10, 20, 30), (Vector3)mesh.bindposes[0].GetColumn(3));
                Assert.AreEqual(Matrix4x4.identity, mesh.bindposes[1]);
                var actual = mesh.GetAllBoneWeights();
                Assert.AreEqual(3, actual.Length);
                Assert.AreEqual(0, actual[0].boneIndex); Assert.AreEqual(1, actual[0].weight);
                Assert.AreEqual(1, actual[1].boneIndex); Assert.AreEqual(1, actual[2].boneIndex);
            }
            finally { UnityEngine.Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void SkinnedRendererDeformsWeightedVerticesAndRetainsUnweightedOnes()
        {
            var root = new GameObject("root");
            var joint = new GameObject("joint"); joint.transform.SetParent(root.transform, false);
            joint.transform.localPosition = Vector3.right;
            var target = new GameObject("mesh"); target.transform.SetParent(root.transform, false);
            var mesh = new Mesh
            {
                vertices = new[] { Vector3.right, Vector3.up, Vector3.zero }, triangles = new[] { 0, 1, 2 }
            };
            var baked = new Mesh();
            try
            {
                target.AddComponent<MeshFilter>().sharedMesh = mesh; target.AddComponent<MeshRenderer>();
                var weights = Array.CreateInstance(Native("VertexWeight"), 1);
                weights.SetValue(Record("VertexWeight", ("Vertex", 0), ("Weight", 1f)), 0);
                var bones = Array.CreateInstance(Native("BoneData"), 1);
                bones.SetValue(Record("BoneData", ("Node", 1), ("InverseBind", new float[]
                    { 1, 0, 0, -1, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 }), ("Weights", weights)), 0);
                Invoke("AssimpModelAnimation", "SetSkin", mesh, bones, Matrix4x4.identity, 1f);
                var type = Runtime.GetType("TiltBrush.AssimpModelAnimation+Deformation", true);
                var deformation = Activator.CreateInstance(type);
                type.GetField("Bones").SetValue(deformation, new[] { 1 });
                type.GetField("Defaults").SetValue(deformation, new float[0]);
                var renderer = (SkinnedMeshRenderer)Invoke("AssimpModelAnimation", "BindRenderer",
                    target, mesh, deformation, new[] { root, joint });
                renderer.BakeMesh(baked);
                Assert.That(Vector3.Distance(baked.vertices[0], Vector3.right), Is.LessThan(0.0001f));
                joint.transform.localPosition = Vector3.right * 3;
                renderer.BakeMesh(baked);
                Assert.That(Vector3.Distance(baked.vertices[0], Vector3.right * 3), Is.LessThan(0.0001f));
                Assert.That(Vector3.Distance(baked.vertices[1], Vector3.up), Is.LessThan(0.0001f));
                Assert.That(Vector3.Distance(baked.vertices[2], Vector3.zero), Is.LessThan(0.0001f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(mesh); UnityEngine.Object.DestroyImmediate(baked);
            }
        }

        [Test]
        public void HiddenCloneRetainsSourceCurvesAndRemapsSourceNodes()
        {
            var root = new GameObject("root");
            var node = new GameObject("node"); node.transform.SetParent(root.transform, false);
            GameObject clone = null;
            try
            {
                var type = Runtime.GetType("TiltBrush.AssimpAnimationSource", true);
                var component = root.AddComponent(type);
                var clips = Array.CreateInstance(Native("AnimationData"), 1);
                clips.SetValue(Record("AnimationData", ("Name", "take"), ("Duration", 48.0), ("TicksPerSecond", 24.0)), 0);
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                type.GetField("Clips", flags).SetValue(component, clips);
                type.GetField("Nodes", flags).SetValue(component, new[] { node.transform });
                root.SetActive(false); clone = UnityEngine.Object.Instantiate(root);
                var copied = clone.GetComponent(type);
                var copiedClips = (Array)type.GetField("Clips", flags).GetValue(copied);
                Assert.AreEqual("take", Native("AnimationData").GetField("Name").GetValue(copiedClips.GetValue(0)));
                var copiedNodes = (Transform[])type.GetField("Nodes", flags).GetValue(copied);
                Assert.IsTrue(clone.transform.GetChild(0) == copiedNodes[0]);
                Assert.IsFalse(node.transform == copiedNodes[0]);
            }
            finally { UnityEngine.Object.DestroyImmediate(clone); UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void FinalizedModelNamesKeepAnimationBindingsAfterAdoptionNaming()
        {
            var root = new GameObject("root");
            var target = new GameObject("target"); target.transform.SetParent(root.transform, false);
            var clip = new AnimationClip { legacy = true };
            try
            {
                var naming = typeof(Model).GetMethod("GenerateUniqueNames", BindingFlags.Static | BindingFlags.NonPublic);
                naming.Invoke(null, new object[] { root.transform });
                string path = (string)Invoke("AssimpAnimationClips", "Path", root.transform, target.transform);
                Invoke("AssimpAnimationClips", "VectorCurves", clip, path, "localPosition",
                    Keys(Key(0, 0, 0, 0), Key(24, 1, 2, 3)), Vector3.zero,
                    (Func<Vector3, Vector3>)(v => v), 24.0, 24.0, Behavior());
                // Model adoption calls the naming pass again on the imported tree.
                naming.Invoke(null, new object[] { root.transform });
                clip.SampleAnimation(root, 0.5f);
                Assert.That(Vector3.Distance(new Vector3(0.5f, 1, 1.5f), target.transform.localPosition), Is.LessThan(0.0001f));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(clip); }
        }
    }
}
