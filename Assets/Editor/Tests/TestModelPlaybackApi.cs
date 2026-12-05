// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.
using System;
using System.Reflection;
using System.Threading.Tasks;
using MoonSharp.Interpreter;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestModelPlaybackApi
    {
        [Test]
        public void ModelQueriesReadPublishedSnapshotsWithoutLiveUnityObjects()
        {
            var first = new GameObject("First model snapshot");
            var last = new GameObject("Last model snapshot");
            try
            {
                var firstPlayback = first.AddComponent<ModelPlaybackController>();
                var lastPlayback = last.AddComponent<ModelPlaybackController>();
                firstPlayback.Restore(new ModelPlaybackState { Volume = 0.25f });
                lastPlayback.Restore(new ModelPlaybackState { Volume = 0.75f });
                ApiMainThreadObserver.PublishModelSnapshots(new[] { firstPlayback, lastPlayback });
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(last);

                // Query on the listener's kind of thread, after the source objects
                // are gone. The published values and negative indices still work.
                Task.Run(() =>
                {
                    Assert.AreEqual(0.25f, JObject.Parse(ApiMethods.QueryModelPlayback(0))["volume"].Value<float>());
                    Assert.AreEqual(0.75f, JObject.Parse(ApiMethods.QueryModelPlayback(-1))["volume"].Value<float>());
                    StringAssert.StartsWith("error: Model index 2 is out of range (2 active models)", ApiMethods.QueryModelPlayback(2));
                    Assert.AreEqual("error: Model playback is not ready or not supported", ApiMethods.QueryModelViewpoints(-1));
                }).GetAwaiter().GetResult();

                ApiMainThreadObserver.PublishModelSnapshots(Array.Empty<ModelPlaybackController>());
                StringAssert.StartsWith("error: Model index 0 is out of range (0 active models)", ApiMethods.QueryModelPlayback(0));
            }
            finally
            {
                ApiMainThreadObserver.PublishModelSnapshots(Array.Empty<ModelPlaybackController>());
                if (first != null) UnityEngine.Object.DestroyImmediate(first);
                if (last != null) UnityEngine.Object.DestroyImmediate(last);
            }
        }

        [Test]
        public void ViewpointQueriesDoNotClearRestoreFailures()
        {
            var model = new GameObject("Failed restore snapshot");
            var clip = AudioClip.Create("Ready audio", 1, 1, 44100, false);
            try
            {
                model.AddComponent<AudioSource>().clip = clip;
                var playback = model.AddComponent<ModelPlaybackController>();
                playback.Bind(model.transform);
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                typeof(ModelPlaybackController).GetField("m_InitialState", flags)
                    .SetValue(playback, new ModelPlaybackState());
                typeof(ModelPlaybackController).GetField("m_RestoreFailed", flags).SetValue(playback, true);
                typeof(ModelPlaybackController).GetProperty("LastError").SetValue(playback, "Restore failed");

                ApiMainThreadObserver.PublishModelSnapshots(new[] { playback });

                Assert.AreEqual("Restore failed", playback.LastError);
                Assert.AreEqual("Restore failed", JObject.Parse(ApiMethods.QueryModelPlayback(0))["error"].Value<string>());
                Assert.AreEqual("error: This model has no IMM viewpoints", ApiMethods.QueryModelViewpoints(0));
                Assert.IsTrue((bool)typeof(ModelPlaybackController).GetField("m_RestoreFailed", flags).GetValue(playback));
            }
            finally
            {
                ApiMainThreadObserver.PublishModelSnapshots(Array.Empty<ModelPlaybackController>());
                UnityEngine.Object.DestroyImmediate(model);
                UnityEngine.Object.DestroyImmediate(clip);
            }
        }

        [TestCase(0, 2, 0)]
        [TestCase(-1, 2, 1)]
        [TestCase(-2, 2, 0)]
        public void ModelIndicesSupportNegativeOffsets(int index, int count, int expected)
        {
            Assert.AreEqual(expected, ApiMethods.NormalizeModelPlaybackIndex(index, count));
        }
        [TestCase(0, 0)]
        [TestCase(2, 2)]
        [TestCase(-3, 2)]
        [TestCase(int.MinValue, 2)]
        public void InvalidModelIndicesAreUsefulCompletedErrors(int index, int count)
        {
            var result = ApiMethods.InvokeModelPlayback(() => ApiMethods.NormalizeModelPlaybackIndex(index, count).ToString());
            StringAssert.StartsWith($"error: Model index {index} is out of range ({count} active models)", result);
        }
        [Test]
        public void ExpectedPlaybackFailuresCompleteWithAnError()
        {
            StringAssert.StartsWith("error: ", ApiMethods.InvokeModelPlayback(() => throw new ArgumentOutOfRangeException("index")));
            Assert.AreEqual("error: Model playback is busy",
                ApiMethods.InvokeModelPlayback(() => throw new InvalidOperationException("Model playback is busy")));
            Assert.AreEqual("error: This model has no animation clips",
                ApiMethods.InvokeModelPlayback(() => throw new InvalidOperationException("This model has no animation clips")));
            Assert.Throws<NullReferenceException>(() =>
                ApiMethods.InvokeModelPlayback(() => throw new NullReferenceException("unexpected failure")));
        }

        [Test]
        public void MalformedHttpParametersCompleteWithAnError()
        {
            Assert.AreEqual("error: Expected a number", ApiManager.InvokeEndpointForStatus(() => throw new FormatException("Expected a number")));
            StringAssert.StartsWith("error: ", ApiManager.InvokeEndpointForStatus(() => throw new ArgumentException("Missing index")));
            Assert.Throws<InvalidOperationException>(() => ApiManager.InvokeEndpointForStatus(() => throw new InvalidOperationException("unexpected failure")));
        }

        [Test]
        public void LuaReportsDeletedModelsThroughPcall()
        {
            UserData.RegisterType<ModelApiWrapper>();
            var script = new Script();
            script.Globals["model"] = new ModelApiWrapper(null);
            var result = script.DoString("local ok, err = pcall(function() model:Pause() end); return ok, tostring(err)");
            Assert.IsFalse(result.Tuple[0].Boolean);
            StringAssert.Contains("Model instance no longer exists", result.Tuple[1].String);
        }
    }
}
