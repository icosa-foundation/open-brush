// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestAssimpModelResources
    {
        static Type ResourcesType => typeof(Model).Assembly.GetType("TiltBrush.AssimpModelResources", true);
        static void Initialize(GameObject root, IEnumerable<UnityEngine.Object> assets) =>
            ResourcesType.GetMethod("Initialize", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(root.AddComponent(ResourcesType), new object[] { assets });

        [TestCase(false)]
        [TestCase(true)]
        public void HiddenBorrowersKeepAllAssetsUntilTheFinalInstanceIsDestroyed(bool destroyTemplateFirst)
        {
            var root = new GameObject("Assimp template"); GameObject clone = null;
            var mesh = new Mesh(); var texture = new Texture2D(2, 2);
            var material = new Material(Shader.Find("Hidden/InternalErrorShader"));
            var clip = new AnimationClip { legacy = true };
            var assets = new UnityEngine.Object[] { mesh, texture, material, clip, mesh };
            try
            {
                Initialize(root, assets); root.SetActive(false);
                clone = UnityEngine.Object.Instantiate(root);
                // Actual ModelWidget and preview clones activate immediately.
                // Later hiding them must retain their cache registration.
                clone.SetActive(true); clone.SetActive(false);
                clone.SetActive(true); clone.SetActive(false);
                if (destroyTemplateFirst) { UnityEngine.Object.DestroyImmediate(root); root = null; }
                else { UnityEngine.Object.DestroyImmediate(clone); clone = null; }
                foreach (var asset in assets) Assert.IsTrue(asset != null, "A remaining borrower lost an imported resource");
                if (root != null) { UnityEngine.Object.DestroyImmediate(root); root = null; }
                if (clone != null) { UnityEngine.Object.DestroyImmediate(clone); clone = null; }
                foreach (var asset in assets) Assert.IsTrue(asset == null, "The final borrower left an imported resource alive");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(clone);
                foreach (var asset in assets) if (asset != null) UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void ImportedStaticModelUsesTheSameSharedResourceOwnership()
        {
            var settings = UnityEditor.AssetDatabase.FindAssets("t:TbtSettings")
                .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
                .Select(UnityEditor.AssetDatabase.LoadAssetAtPath<TiltBrushToolkit.TbtSettings>)
                .First(item => item != null && item.m_PbrOpaqueDoubleSided.material != null &&
                               item.m_PbrOpaqueDoubleSided.descriptor != null);
            var readerType = typeof(Model).Assembly.GetType("TiltBrush.AssimpModelReader", true);
            string path = Path.GetFullPath("Support/Assimp/TestModels/triangle-ascii.stl");
            var result = readerType.GetMethod("Import").Invoke(Activator.CreateInstance(readerType, new object[] { path, settings }), null);
            var root = (GameObject)result.GetType().GetField("Item1").GetValue(result);
            GameObject clone = null;
            var mesh = root.GetComponentInChildren<MeshFilter>().sharedMesh;
            var material = root.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            try
            {
                Assert.IsNotNull(root.GetComponent(ResourcesType));
                root.SetActive(false); clone = UnityEngine.Object.Instantiate(root); clone.SetActive(true);
                UnityEngine.Object.DestroyImmediate(root); root = null;
                Assert.IsTrue(mesh != null && material != null);
                Assert.IsTrue(clone.GetComponentInChildren<MeshFilter>().sharedMesh == mesh);
                UnityEngine.Object.DestroyImmediate(clone); clone = null;
                Assert.IsTrue(mesh == null && material == null);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(clone); }
        }
    }
}
