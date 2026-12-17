// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.

using System.Reflection;
using NUnit.Framework;
using TiltBrush.MeshEditing;
using TiltBrushToolkit;
using UnityEditor;
using UnityEngine;

namespace TiltBrush
{
    public class TestImportMaterialCollector
    {
        private static readonly FieldInfo s_SettingsInstance = typeof(TbtSettings).GetField(
            "sm_Instance", BindingFlags.Static | BindingFlags.NonPublic);
        private TbtSettings m_PreviousSettings;

        [SetUp]
        public void SetUp()
        {
            m_PreviousSettings = (TbtSettings)s_SettingsInstance.GetValue(null);
            var settings = AssetDatabase.LoadAssetAtPath<TbtSettings>("Assets/TiltBrushToolkitSettings.asset");
            Assert.IsNotNull(settings);
            s_SettingsInstance.SetValue(null, settings);
        }

        [TearDown]
        public void TearDown() => s_SettingsInstance.SetValue(null, m_PreviousSettings);

        [TestCase(false, .8f, .9f)]
        [TestCase(true, .3f, .4f)]
        [TestCase(false, 0f, 0f)]
        [TestCase(true, 1f, 1f)]
        public void ShapeMaterialSnapshotPreservesMetallicAndSmoothness(bool transparent, float metallic, float smoothness)
        {
            var template = Resources.Load<Material>($"ShapeMaterials/Lit{(transparent ? "Transparent" : "Opaque")}");
            Assert.IsNotNull(template);
            var material = new Material(template);
            try
            {
                EditableModelMaterialRenderer.Apply(material, new EditableModelMaterialData
                {
                    Transparent = transparent,
                    Metallic = metallic,
                    Smoothness = smoothness,
                    Opacity = transparent ? .4f : 1f
                }, Color.white);
                var collector = new ImportMaterialCollector(string.Empty, "shape-material-test");
                collector.Add(material);
                var snapshot = (DynamicExportableMaterial)collector.GetExportableMaterial(material);

                Assert.AreEqual(metallic, snapshot.MetallicFactor, 1e-6f);
                Assert.AreEqual(1f - smoothness, snapshot.RoughnessFactor, 1e-6f);
                Assert.AreEqual(metallic, material.GetFloat("_Metallic"), 1e-6f);
                Assert.AreEqual(smoothness, material.GetFloat("_Glossiness"), 1e-6f);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ShapeMaterialSnapshotPreservesTransparency(bool unlit, bool transparent)
        {
            var template = Resources.Load<Material>(
                $"ShapeMaterials/{(unlit ? "Unlit" : "Lit")}{(transparent ? "Transparent" : "Opaque")}");
            Assert.IsNotNull(template);
            var material = new Material(template);
            try
            {
                EditableModelMaterialRenderer.Apply(material, new EditableModelMaterialData
                {
                    Unlit = unlit,
                    Transparent = transparent,
                    Opacity = .4f
                }, Color.white);
                var collector = new ImportMaterialCollector(string.Empty, "shape-transparency-test");
                collector.Add(material);
                var snapshot = (DynamicExportableMaterial)collector.GetExportableMaterial(material);

                Assert.AreEqual(transparent ? ExportableMaterialBlendMode.AlphaBlend : ExportableMaterialBlendMode.None,
                    snapshot.BlendMode);
                Assert.AreEqual(transparent ? .4f : 1f, snapshot.BaseColorFactor.a, 1e-6f);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void SnapshotPreservesExplicitPbrFactors()
        {
            var material = new Material(TbtSettings.Instance.m_PbrOpaqueSingleSided.material);
            try
            {
                Assert.IsTrue(material.HasProperty("_MetallicFactor"));
                Assert.IsTrue(material.HasProperty("_RoughnessFactor"));
                material.SetFloat("_MetallicFactor", .25f);
                material.SetFloat("_RoughnessFactor", .6f);
                var collector = new ImportMaterialCollector(string.Empty, "pbr-factor-test");
                collector.Add(material);
                var snapshot = (DynamicExportableMaterial)collector.GetExportableMaterial(material);

                Assert.AreEqual(.25f, snapshot.MetallicFactor, 1e-6f);
                Assert.AreEqual(.6f, snapshot.RoughnessFactor, 1e-6f);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }
    }
}
