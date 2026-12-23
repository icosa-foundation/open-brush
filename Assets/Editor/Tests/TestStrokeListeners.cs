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
using System.Globalization;
using System.Linq;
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
        public void TestAbsoluteSizeIgnoresLocale()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                var commands = ApiManager.BuildStrokeCommands(kPoints, Guid.Empty, Color.red, 1, 2.5f);
                Assert.AreEqual("2.5", commands.Single(c => c.Key == "brush.size.absolute").Value);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }
    }
}
