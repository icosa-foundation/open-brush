// Copyright 2026 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestStrokeListeners
    {
        private static readonly PointerManager.ControlPoint[] kPoints =
        {
            new PointerManager.ControlPoint { m_Pos = Vector3.zero, m_Orient = Quaternion.identity, m_Pressure = 1 },
            new PointerManager.ControlPoint { m_Pos = Vector3.one, m_Orient = Quaternion.identity, m_Pressure = 0.5f },
        };

        [TestCase(false)]
        [TestCase(true)]
        public void TestFullStroke(bool json)
        {
            var guid = new Guid("6a1cf9f9-032c-45ec-9b1d-a6680bee30f7");
            var points = kPoints.ToArray();
            points[1].m_TimestampMs = 4000000000u;
            var data = StrokePacket.Encode(points, guid, new Color(1, .25f, 0, .75f), .8f, 10, -42, 37, json);
            if (json)
            {
                // Integer millisecond timestamps must stay integers for typed receivers.
                StringAssert.Contains(",4000000000]", Encoding.UTF8.GetString(data));
            }
            else
            {
                Assert.AreEqual(56 + 2 * 36, data.Length);
                Assert.AreEqual("OBS1", Encoding.ASCII.GetString(data, 0, 4));
            }
            var listener = new StrokeListener(new Uri("http://localhost/"), json, true);
            listener.Enqueue(data);
            listener.Enqueue(data);
            var body = StrokeListener.Compress(listener.TakeBatch());
            var strokes = StrokePacket.Read(new MemoryStream(body), json ? StrokePacket.Json : StrokePacket.Binary, true);
            Assert.AreEqual(json ? 1 : 2, strokes.Count);
            var s = strokes[0];
            Assert.AreEqual(guid.ToString(), s.Brush);
            Assert.AreEqual(.75f, s.Color.a);
            Assert.AreEqual(.8f, s.Size);
            Assert.AreEqual(10, s.Scale);
            Assert.AreEqual(-42, s.Seed);
            Assert.AreEqual(4000000000u, s.Points[1].m_TimestampMs);
            Assert.AreEqual(.5f, s.Points[1].m_Pressure);
        }

        [Test]
        public void TestDeliversToInsecureLocalListener()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var url = new Uri($"http://localhost:{port}/");
            using var server = new HttpListener();
            server.Prefixes.Add(url.ToString());
            server.Start();
            var incoming = server.GetContextAsync();
            var send = StrokeHttp.Post(url, new byte[] { 1, 2, 3 }, StrokePacket.Binary);
            Assert.IsTrue(incoming.Wait(5000), "Nothing arrived");
            var context = incoming.Result;
            var body = new MemoryStream();
            context.Request.InputStream.CopyTo(body);
            context.Response.Close();
            Assert.IsTrue(send.Wait(5000), "Send did not finish");
            Assert.IsNull(send.Result);
            Assert.AreEqual(StrokePacket.Binary, context.Request.ContentType);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, body.ToArray());
        }

        [Test]
        public void TestMinimalSender()
        {
            var bytes = Encoding.UTF8.GetBytes(
                @"{""brush"":""Ink"",""color"":[1,0,0],""size"":0.5,""points"":[[0,0,0],[1,0,0],[2,1,0]]}");
            var s = StrokePacket.Read(new MemoryStream(bytes), StrokePacket.Json, false).Single();
            Assert.AreEqual("Ink", s.Brush);
            Assert.AreEqual(1, s.Scale);
            Assert.AreEqual(1, s.Color.a);
            Assert.AreEqual(1, s.Points[0].m_Orient.w);
            Assert.AreEqual(1, s.Points[0].m_Pressure);
            Assert.AreEqual(32, s.Points[2].m_TimestampMs);
        }

        [Test]
        public void TestTruncatedBatchIsRejected()
        {
            var data = StrokePacket.Encode(kPoints, Guid.Empty, Color.red, 1, 1, 0, 0, false);
            var truncated = new MemoryStream(data.Concat(data.Take(70)).ToArray());
            Assert.Throws<InvalidDataException>(() => StrokePacket.Read(truncated, StrokePacket.Binary, false));
        }

        [Test]
        public void TestAbsoluteSizeFollowsNormalizedSizeAndPrecedesStroke()
        {
            var commands = ApiManager.BuildStrokeCommands(kPoints, Guid.Empty, Color.red, 0.5f, 2.5f);
            CollectionAssert.AreEqual(
                new[] { "brush.type", "brush.size.set", "brush.size.absolute", "color.set.rgb", "draw.stroke" },
                commands.Select(c => c.Key));
            Assert.AreEqual("0.5", commands[1].Value);
            Assert.AreEqual("2.5", commands[2].Value);
        }

        [Test]
        public void TestIncomingStrokeCountRejectsWholeBatchAndRecovers()
        {
            var queue = new ApiManager.IncomingApiQueue();
            var stroke = new StrokePacket { Brush = "Ink", Points = kPoints };
            var backlog = Enumerable.Repeat(stroke, StrokePacket.MaxStrokes - 1).ToArray();
            Assert.AreEqual(HttpStatusCode.Accepted, queue.EnqueueStrokes(backlog));
            var batch = new[] { stroke, stroke };
            Assert.AreEqual(HttpStatusCode.TooManyRequests, queue.EnqueueStrokes(batch));
            Assert.IsTrue(queue.TryDequeue(out _));
            Assert.AreEqual(HttpStatusCode.Accepted, queue.EnqueueStrokes(batch));
            for (int i = 0; i < StrokePacket.MaxStrokes; i++) Assert.IsTrue(queue.TryDequeue(out _));
            Assert.IsFalse(queue.TryDequeue(out _));
        }

        [Test]
        public void TestIncomingStrokeByteBudgetIsReleasedOnDequeue()
        {
            var queue = new ApiManager.IncomingApiQueue();
            var stroke = new StrokePacket { Brush = "Ink", Points = new PointerManager.ControlPoint[1024] };
            var batch = Enumerable.Repeat(stroke, StrokePacket.MaxBytes / stroke.QueuedBytes).ToArray();
            Assert.AreEqual(HttpStatusCode.Accepted, queue.EnqueueStrokes(batch));
            Assert.AreEqual(HttpStatusCode.TooManyRequests, queue.EnqueueStrokes(new[] { stroke }));
            Assert.IsTrue(queue.TryDequeue(out _));
            Assert.AreEqual(HttpStatusCode.Accepted, queue.EnqueueStrokes(new[] { stroke }));
            Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, queue.EnqueueStrokes(batch.Append(stroke).ToArray()));
        }

        [Test]
        public void TestFullListenerDropsWholeStrokeWithoutBlockingOthers()
        {
            var slow = new StrokeCommandQueue();
            var fast = new StrokeCommandQueue();
            var full = new KeyValuePair<string, string>("a", new string('x', StrokePacket.MaxBytes / 2 - 3));
            Assert.IsTrue(slow.TryEnqueue(new[] { full }));
            var stroke = new[]
            {
                new KeyValuePair<string, string>("brush.size.absolute", "2.5"),
                new KeyValuePair<string, string>("draw.stroke", "[0,0,0],[1,1,1]")
            };

            Assert.IsFalse(slow.TryEnqueue(stroke));
            Assert.IsTrue(fast.TryEnqueue(stroke));
            foreach (var command in stroke) Assert.AreEqual(command, fast.Dequeue());
            Assert.AreEqual(1, slow.Count);
            Assert.AreEqual(full, slow.Dequeue());
            Assert.IsTrue(slow.TryEnqueue(stroke));
        }

        [Test]
        public void TestAbsoluteSizeIgnoresLocale()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var commands = ApiManager.BuildStrokeCommands(kPoints, Guid.Empty, Color.red, 1, 2.5f);
                var width = commands.Single(c => c.Key == "brush.size.absolute");
                Assert.AreEqual("2.5", width.Value);
                var endpoint = new ApiEndpoint(width.Key, "")
                {
                    parameterInfo = typeof(ApiMethods).GetMethod(nameof(ApiMethods.BrushSizeAbsolute)).GetParameters()
                };
                Assert.AreEqual(2.5f, endpoint.DecodeParams(width.Value).Single());
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }
    }
}
