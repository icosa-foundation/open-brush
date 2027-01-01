// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.
using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityGLTF;

namespace TiltBrush
{
    internal class TestModelAnimationExport
    {
        [TestCase(false)]
        [TestCase(true)]
        public void ModernGlbRetainsEveryLegacyClipAfterSelection(bool selectWalk)
        {
            var root = new GameObject("Animated model");
            var target = new GameObject("Animated child");
            target.transform.SetParent(root.transform, false);
            var idle = CreateClip("idle", 1);
            var walk = CreateClip("walk", 2);
            var settings = ScriptableObject.CreateInstance<GLTFSettings>();
            settings.ExportAnimations = true;
            // This fixture has no sketch or App camera; exercise UnityGLTF's hierarchy exporter directly.
            settings.ExportPlugins.RemoveAll(plugin => plugin is OpenBrushExportPlugin);
            try
            {
                var player = root.AddComponent<PlayGltfAnimationClip>();
                player.PlayAnimation(new[] { idle, walk });
                if (selectWalk) player.SelectClip("walk");

                var exporter = new GLTFSceneExporter(new[] { root.transform }, new ExportContext(settings));
                byte[] glb = exporter.SaveGLBToByteArray("Model clips");
                Assert.AreEqual(0x46546c67, BitConverter.ToInt32(glb, 0), "GLB magic");
                Assert.AreEqual(0x4e4f534a, BitConverter.ToInt32(glb, 16), "JSON chunk");
                var json = JObject.Parse(Encoding.UTF8.GetString(glb, 20, BitConverter.ToInt32(glb, 12)));
                var animations = (JArray)json["animations"];
                Assert.IsNotNull(animations);
                CollectionAssert.AreEquivalent(new[] { "idle", "walk" },
                    animations.Select(animation => (string)animation["name"]).ToArray());
                Assert.IsTrue(animations.All(animation => ((JArray)animation["channels"]).Count > 0));
                Assert.AreEqual(selectWalk ? walk : idle, root.GetComponent<Animation>().clip,
                    "The default clip must follow playback selection without discarding the other clips.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(idle);
                UnityEngine.Object.DestroyImmediate(walk);
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        static AnimationClip CreateClip(string name, float distance)
        {
            var clip = new AnimationClip { name = name, legacy = true };
            clip.SetCurve("Animated child", typeof(Transform), "localPosition.x",
                AnimationCurve.Linear(0, 0, 1, distance));
            return clip;
        }
    }
}
