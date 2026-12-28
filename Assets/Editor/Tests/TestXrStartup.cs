// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using NUnit.Framework;

namespace TiltBrush
{
    [Parallelizable(ParallelScope.None)]
    public class TestXrStartup
    {
        [Test]
        public void RuntimeSelectionRespectsPlatformDefaultsAndUserOverrides()
        {
            const string variable = "XR_RUNTIME_JSON";
            string original = System.Environment.GetEnvironmentVariable(variable);
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var flags = new UserConfig.FlagsConfig();
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
                const bool disabledByDefault = true;
#else
                const bool disabledByDefault = false;
#endif
                System.Environment.SetEnvironmentVariable(variable, null);
                Assert.AreEqual(disabledByDefault, flags.DisableXrMode);
                flags.DisableXrMode = false;
                Assert.AreEqual(disabledByDefault, flags.DisableXrMode);

                System.Environment.SetEnvironmentVariable(variable, path);
                Assert.AreEqual(disabledByDefault, flags.DisableXrMode, "Missing manifest");

                File.WriteAllText(path, "{}");
                Assert.IsFalse(new UserConfig.FlagsConfig().DisableXrMode, "Runtime with default flags");
                Assert.IsFalse(flags.DisableXrMode, "Explicit runtime selection");
                flags.DisableXrMode = true;
                Assert.IsTrue(flags.DisableXrMode);
                flags.DisableXrMode = false;
                flags.EnableMonoscopicMode = true;
                Assert.IsTrue(flags.DisableXrMode);
            }
            finally
            {
                System.Environment.SetEnvironmentVariable(variable, original);
                File.Delete(path);
            }
        }
    }
}
