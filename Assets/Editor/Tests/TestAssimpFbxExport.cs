// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#if FBX_SUPPORTED
using System;
using System.IO;
using System.Reflection;
using Autodesk.Fbx;
using NUnit.Framework;
using UnityEngine;
using static TiltBrush.ExportUtils;

namespace TiltBrush
{
    internal class TestAssimpFbxExport
    {
        [TestCase(false)]
        [TestCase(true)]
        public void PreservesGroupedTransformOnlyReferences(bool binary)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
                Assert.Ignore("Requires the packaged Windows Assimp bridge");
            string directory = Path.Combine(Path.GetTempPath(), $"OpenBrush-AssimpReferences-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "references.fbx");
            var payload = new SceneStatePayload(AxisConvention.kFbxAccordingToUnity, null);
            var ungrouped = new XformPayload(0)
            {
                name = "video_0",
                xform = Matrix4x4.TRS(new Vector3(1, -2, 3), Quaternion.Euler(13, 27, -41), new Vector3(2, 3, 4))
            };
            var grouped = new XformPayload(42)
            {
                name = "model_7",
                xform = Matrix4x4.TRS(new Vector3(-4, 5, -6), Quaternion.Euler(-11, 37, 19), new Vector3(3, 2, 5))
            };
            payload.referenceThings.Add(ungrouped);
            payload.referenceThings.Add(grouped);
            try
            {
                var exporter = typeof(Model).Assembly.GetType("TiltBrush.ExportAssimpFbx", true);
                var export = exporter.GetMethod("ExportPayload", BindingFlags.NonPublic | BindingFlags.Static);
                Assert.AreEqual(true, export.Invoke(null, new object[] { payload, path, binary }));
                using (var manager = FbxManager.Create())
                using (var settings = FbxIOSettings.Create(manager, Globals.IOSROOT))
                using (var scene = FbxScene.Create(manager, "ReferenceExportCheck"))
                using (var importer = FbxImporter.Create(manager, "ReferenceExportImporter"))
                {
                    manager.SetIOSettings(settings);
                    Assert.IsTrue(importer.Initialize(path, -1, settings));
                    Assert.IsTrue(importer.Import(scene));
                    var root = scene.GetRootNode();
                    var rootReference = FindNode(root, "reference_video_0");
                    var groupedReference = FindNode(root, "reference_model_7");
                    Assert.IsNotNull(rootReference);
                    Assert.IsNotNull(groupedReference);
                    Assert.AreEqual(root, rootReference.GetParent());
                    Assert.AreEqual("group_42", groupedReference.GetParent().GetName());
                    Assert.IsNull(rootReference.GetMesh());
                    Assert.IsNull(groupedReference.GetMesh());
                    AssertTransform(ungrouped.xform, rootReference.EvaluateLocalTransform());
                    AssertTransform(grouped.xform, groupedReference.EvaluateLocalTransform());
                }
            }
            finally
            {
                payload.Destroy();
                File.Delete(path);
                Directory.Delete(directory);
            }
        }

        static FbxNode FindNode(FbxNode node, string name)
        {
            if (node.GetName() == name) return node;
            for (int i = 0; i < node.GetChildCount(); ++i)
            {
                var found = FindNode(node.GetChild(i), name);
                if (found != null) return found;
            }
            return null;
        }

        static void AssertTransform(Matrix4x4 expected, FbxAMatrix actual)
        {
            foreach (var point in new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.forward })
            {
                var expectedPoint = expected.MultiplyPoint3x4(point);
                var actualPoint = actual.MultT(new FbxVector4(point.x, point.y, point.z, 1));
                Assert.That(actualPoint.X, Is.EqualTo(expectedPoint.x).Within(0.0001), $"Transformed {point}: X");
                Assert.That(actualPoint.Y, Is.EqualTo(expectedPoint.y).Within(0.0001), $"Transformed {point}: Y");
                Assert.That(actualPoint.Z, Is.EqualTo(expectedPoint.z).Within(0.0001), $"Transformed {point}: Z");
            }
        }
    }
}
#endif
