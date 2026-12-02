// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestFbxExportConfig
    {
        [TestCase("static", false)]
        [TestCase("uninitialized", false)]
        [TestCase("clip", true)]
        [TestCase("skin", true)]
        public void LegacyFbxRejectsHierarchyDataInsteadOfDroppingIt(string kind, bool reject)
        {
            var root = new GameObject("Legacy FBX eligibility");
            var clip = new AnimationClip { name = "idle", legacy = true };
            try
            {
                if (kind == "skin") root.AddComponent<SkinnedMeshRenderer>();
                if (kind == "clip" || kind == "uninitialized")
                {
                    var player = root.AddComponent<PlayGltfAnimationClip>();
                    if (kind == "clip") typeof(PlayGltfAnimationClip)
                        .GetField("m_SelectedClip", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(player, clip);
                }
                var validate = typeof(Model).Assembly.GetType("TiltBrush.ExportCollector", true)
                    .GetMethod("ValidateLegacyFbxModelRoot", BindingFlags.Static | BindingFlags.NonPublic);
                if (reject)
                {
                    var error = Assert.Throws<TargetInvocationException>(() => validate.Invoke(null, new object[] { root.transform }));
                    Assert.IsInstanceOf<NotSupportedException>(error.InnerException);
                    StringAssert.Contains("Assimp", error.InnerException.Message);
                }
                else Assert.DoesNotThrow(() => validate.Invoke(null, new object[] { root.transform }));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(clip); }
        }

        static bool HasVersionOverride(UserConfig.ExportConfig config)
        {
            return (bool)typeof(UserConfig.ExportConfig)
                .GetProperty("HasFbxVersionOverride", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(config);
        }

        [TestCase("{}", false, "FBX201400")]
        [TestCase("{\"ExportFbxVersion\":null}", false, "FBX201400")]
        [TestCase("{\"ExportFbxVersion\":\"\"}", false, "")]
        [TestCase("{\"ExportFbxVersion\":\"FBX201400\"}", true, "FBX201400")]
        [TestCase("{\"ExportFbxVersion\":\"FBX202000\"}", true, "FBX202000")]
        public void DistinguishesConfiguredVersionFromSdkDefault(string json, bool expectedOverride,
            string expectedSdkVersion)
        {
            var config = JsonConvert.DeserializeObject<UserConfig.ExportConfig>(json);
            Assert.AreEqual(expectedOverride, HasVersionOverride(config));
            Assert.AreEqual(expectedSdkVersion, config.ExportFbxVersion);
        }

        [TestCase(null)]
        [TestCase("")]
        public void ClearingConfiguredVersionRemovesOverride(string clearedVersion)
        {
            var config = new UserConfig.ExportConfig { ExportFbxVersion = "FBX201400" };
            Assert.IsTrue(HasVersionOverride(config));
            config.ExportFbxVersion = clearedVersion;
            Assert.IsFalse(HasVersionOverride(config));
        }

        [Test]
        public void OverrideDetectionIsNotAUserConfigSetting()
        {
            var config = new UserConfig.ExportConfig { ExportFbxVersion = "FBX201400" };
            var json = JObject.FromObject(config);
            Assert.IsNull(json.Property("HasFbxVersionOverride"));
            Assert.AreEqual("FBX201400", (string)json["ExportFbxVersion"]);
            Assert.IsTrue(HasVersionOverride(json.ToObject<UserConfig.ExportConfig>()));
        }
    }
}
