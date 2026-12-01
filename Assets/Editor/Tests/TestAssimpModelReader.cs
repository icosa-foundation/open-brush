// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestAssimpModelReader
    {
        // Signed points checked against FbxAxisSystem.DeepConvertScene, including both
        // handednesses. Bounds sizes alone cannot detect a mirrored import.
        [TestCase(0, 1, 1, 1, 2, 1, true, 1, 2, -3)] // Maya Y-up.
        [TestCase(0, 1, 2, 1, 1, -1, true, 1, 3, 2)] // Max Z-up / embedded ASCII box.
        [TestCase(0, -1, 1, 1, 2, 1, true, -1, 2, -3)] // DirectX.
        [TestCase(0, -1, 1, 1, 2, -1, true, -1, 2, 3)] // Open Brush FBX exports.
        [TestCase(0, 1, 1, 1, 2, -1, true, 1, 2, 3)] // Already uses Unity axes.
        [TestCase(0, 1, 1, 1, 2, -1, false, -1, 2, 3)] // Assimp 3DS conversion unchanged.
        [TestCase(0, 1, 2, 1, 1, 1, false, -1, 3, -2)] // Assimp STL conversion unchanged.
        public void ConvertsSignedAxesWithoutMirroring(int rightAxis, int rightSign,
            int upAxis, int upSign, int frontAxis, int frontSign, bool fbx,
            float expectedX, float expectedY, float expectedZ)
        {
            var assembly = typeof(Model).Assembly;
            var settingsType = assembly.GetType("TiltBrush.AssimpNative+Settings", true);
            object settings = Activator.CreateInstance(settingsType);
            settingsType.GetField("RightAxis").SetValue(settings, rightAxis);
            settingsType.GetField("RightSign").SetValue(settings, rightSign);
            settingsType.GetField("UpAxis").SetValue(settings, upAxis);
            settingsType.GetField("UpSign").SetValue(settings, upSign);
            settingsType.GetField("FrontAxis").SetValue(settings, frontAxis);
            settingsType.GetField("FrontSign").SetValue(settings, frontSign);
            var readerType = assembly.GetType("TiltBrush.AssimpModelReader", true);
            var method = readerType.GetMethod("ImportBasis", BindingFlags.NonPublic | BindingFlags.Static);
            var basis = (Matrix4x4)method.Invoke(null, new[] { settings, fbx });
            Assert.AreEqual(new Vector3(expectedX, expectedY, expectedZ),
                basis.MultiplyPoint3x4(new Vector3(1, 2, 3)));
        }
    }
}
