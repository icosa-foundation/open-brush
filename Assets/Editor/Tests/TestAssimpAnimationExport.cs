// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using static TiltBrush.ExportUtils;

namespace TiltBrush
{
    internal class TestAssimpAnimationExport
    {
        static readonly Assembly Runtime = typeof(Model).Assembly;
        static Type Type(string name) => Runtime.GetType($"TiltBrush.{name}", true);
        static object Record(string name, params (string name, object value)[] fields)
        {
            var type = Type(name); var result = Activator.CreateInstance(type);
            foreach (var field in fields) type.GetField(field.name).SetValue(result, field.value);
            return result;
        }
        static Array Records(string type, params object[] values)
        {
            var array = Array.CreateInstance(Type(type), values.Length);
            for (int i = 0; i < values.Length; ++i) array.SetValue(values[i], i);
            return array;
        }
        static object Key(double time, float x, float y, float z, float w = 0) => Record("AssimpNative+TransformKey",
            ("Time", time), ("X", x), ("Y", y), ("Z", z), ("W", w), ("Interpolation", 1));
        static object Clip(string name, Vector3 translation)
        {
            var channel = Record("AssimpNative+NodeChannelData",
                ("Info", Record("AssimpNative+NodeChannelInfo", ("Node", 1), ("PreState", 1), ("PostState", 1))),
                ("Positions", Records("AssimpNative+TransformKey", Key(0, 0, 0, 0), Key(24, translation.x, translation.y, translation.z))),
                ("Rotations", Records("AssimpNative+TransformKey", Key(0, 0, 0, 0, 1), Key(24, 0, 0, 0, 1))),
                ("Scales", Records("AssimpNative+TransformKey", Key(0, 1, 1, 1), Key(24, 1, 1, 1))));
            var morph = Record("AssimpNative+MorphChannelData", ("MeshName", "fixture"),
                ("Keys", Records("AssimpNative+MorphKeyData",
                    Record("AssimpNative+MorphKeyData", ("Time", 0.0), ("Targets", new[] { 0 }), ("Weights", new[] { -0.25 })),
                    Record("AssimpNative+MorphKeyData", ("Time", 24.0), ("Targets", new[] { 0 }), ("Weights", new[] { 0.75 })))));
            return Record("AssimpNative+AnimationData", ("Name", name), ("Duration", 24.0), ("TicksPerSecond", 24.0),
                ("Nodes", Records("AssimpNative+NodeChannelData", channel)), ("Morphs", Records("AssimpNative+MorphChannelData", morph)));
        }

        [TestCase(false, 1f)]
        [TestCase(true, 1f)]
        [TestCase(false, 2f)]
        [TestCase(true, 2f)]
        [TestCase(true, -2f)]
        public void ApplicationRoundTripPreservesClipsSkinMorphDefaultsAndMaterialSplits(bool binary, float rootScale)
        {
            if (!(bool)Type("AssimpNative").GetProperty("SupportsAnimationExport", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null))
                Assert.Ignore("Requires Assimp animation writer ABI 9");
            var settings = UnityEditor.AssetDatabase.FindAssets("t:TbtSettings")
                .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
                .Select(UnityEditor.AssetDatabase.LoadAssetAtPath<TiltBrushToolkit.TbtSettings>)
                .First(s => s != null && s.m_PbrOpaqueDoubleSided.material != null && s.m_PbrOpaqueDoubleSided.descriptor != null);
            var owned = new HashSet<UnityEngine.Object>();
            var root = new GameObject("model"); GameObject importedRoot = null;
            if (rootScale != 1f)
            {
                root.transform.SetPositionAndRotation(new Vector3(3, -2, 1), Quaternion.Euler(23, 41, -9));
                root.transform.localScale = new Vector3(rootScale, Mathf.Abs(rootScale) * 1.5f,
                    Mathf.Abs(rootScale) * 0.5f);
            }
            string directory = Path.Combine(Path.GetTempPath(), $"OpenBrush-AnimatedFbx-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            var payload = new SceneStatePayload(AxisConvention.kFbxAccordingToUnity, null);
            try
            {
                var joint = new GameObject("joint"); joint.transform.SetParent(root.transform, false);
                var target = new GameObject("mesh"); target.transform.SetParent(root.transform, false);
                var mesh = new Mesh
                {
                    vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.zero },
                    normals = Enumerable.Repeat(Vector3.forward, 4).ToArray(),
                    colors = Enumerable.Repeat(Color.white, 4).ToArray(),
                    boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 4).ToArray(),
                    bindposes = new[] { Matrix4x4.identity }, subMeshCount = 2
                };
                owned.Add(mesh); mesh.SetTriangles(new[] { 0, 1, 2 }, 0); mesh.SetTriangles(new[] { 3, 2, 1 }, 1);
                mesh.AddBlendShapeFrame("smile", 100, new[] { Vector3.right * 0.2f, Vector3.zero, Vector3.zero, Vector3.right * 0.4f }, null, null);
                var material = new Material(settings.m_PbrOpaqueDoubleSided.material); owned.Add(material);
                var renderer = target.AddComponent<SkinnedMeshRenderer>(); renderer.sharedMesh = mesh;
                renderer.sharedMaterials = new[] { material, material }; renderer.bones = new[] { joint.transform };
                renderer.SetBlendShapeWeight(0, 90); // Current pose must not overwrite the authored 25% default.
                var sourceType = Type("AssimpAnimationSource"); var source = root.AddComponent(sourceType);
                void Set(string name, object value) => sourceType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(source, value);
                Set("Clips", Records("AssimpNative+AnimationData", Clip("idle", Vector3.right), Clip("walk", Vector3.up * 2)));
                Set("Nodes", new[] { root.transform, joint.transform }); Set("Basis", Matrix4x4.identity); Set("Units", 1f);
                Set("Meshes", new[] { mesh }); Set("MeshNames", new[] { "fixture" });
                Set("DefaultMorphWeights", Records("AssimpAnimationSource+MorphDefaults",
                    Record("AssimpAnimationSource+MorphDefaults", ("Weights", new[] { 25f }), ("Names", new[] { "authoredSmile" }))));
                var collector = new ImportMaterialCollector(directory, "animated-fixture");
                collector.Add(material, new DynamicExportableMaterial(settings.m_PbrOpaqueDoubleSided.descriptor, "fixture", Guid.NewGuid(), directory));
                var model = new Model("fbx/animated-fixture.fbx");
                typeof(Model).GetField("m_ImportMaterialCollector", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(model, collector);
                payload.modelHierarchies.Add(new ModelHierarchyPayload
                {
                    model = model, root = root.transform, parentXform = Matrix4x4.identity, group = 0,
                    materials = r => r.sharedMaterials
                });
                string path = Path.Combine(directory, "animated.fbx");
                Assert.AreEqual(true, Type("ExportAssimpFbx").GetMethod("ExportPayload", BindingFlags.NonPublic | BindingFlags.Static)
                    .Invoke(null, new object[] { payload, path, binary }));
                var readerType = Type("AssimpModelReader");
                var imported = readerType.GetMethod("Import").Invoke(Activator.CreateInstance(readerType, new object[] { path, settings }), null);
                importedRoot = (GameObject)imported.GetType().GetField("Item1").GetValue(imported);
                var skins = importedRoot.GetComponentsInChildren<SkinnedMeshRenderer>();
                Assert.AreEqual(2, skins.Length, "Both material splits must retain deformation");
                foreach (var skin in skins)
                {
                    owned.Add(skin.sharedMesh);
                    foreach (var mat in skin.sharedMaterials) owned.Add(mat);
                    Assert.AreEqual(1, skin.sharedMesh.blendShapeCount);
                }
                var importedSource = importedRoot.GetComponent(sourceType);
                var defaults = (Array)sourceType.GetField("DefaultMorphWeights", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(importedSource);
                foreach (var value in defaults)
                {
                    Assert.AreEqual(25f, ((float[])value.GetType().GetField("Weights").GetValue(value))[0]);
                    Assert.AreEqual("authoredSmile", ((string[])value.GetType().GetField("Names").GetValue(value))[0]);
                }
                var player = importedRoot.GetComponent<PlayGltfAnimationClip>();
                CollectionAssert.AreEquivalent(new[] { "idle", "walk" }, player.ClipNames);
                var clips = (AnimationClip[])typeof(PlayGltfAnimationClip).GetField("m_Clips", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(player);
                foreach (var clip in clips) owned.Add(clip);
                foreach (var clip in clips)
                {
                    clip.SampleAnimation(importedRoot, 0.5f);
                    var actual = new List<Vector3>();
                    foreach (var skin in skins)
                    {
                        var baked = new Mesh();
                        try { skin.BakeMesh(baked, true); actual.Add(skin.transform.TransformPoint(baked.vertices[baked.triangles[0]])); }
                        finally { UnityEngine.Object.DestroyImmediate(baked); }
                    }
                    var translation = clip.name == "idle" ? Vector3.right * 0.5f : Vector3.up;
                    var expected = new[] { translation + Vector3.right * 0.05f, translation + Vector3.right * 0.1f };
                    foreach (var point in expected)
                        Assert.That(actual.Min(p => Vector3.Distance(p, root.transform.TransformPoint(point))),
                            Is.LessThan(0.0001f), $"{clip.name}: material-split skin/morph sample");
                }
            }
            finally
            {
                payload.Destroy(); UnityEngine.Object.DestroyImmediate(importedRoot); UnityEngine.Object.DestroyImmediate(root);
                foreach (var item in owned) if (item != null) UnityEngine.Object.DestroyImmediate(item);
                Directory.Delete(directory, true);
            }
        }
    }
}
