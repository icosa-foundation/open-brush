// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace TiltBrush
{
    internal class TestFbxExportConfig
    {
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
