// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using NUnit.Framework;

namespace TiltBrush
{
    public class TestDesktopQuality
    {
        [TestCase(72.00001f, 65, 70)]
        [TestCase(90f, 81, 88)]
        [TestCase(120f, 108, 117)]
        public void ThresholdsFollowHeadset(float hz, int expectedLower, int expectedHigher)
        {
            Assert.IsTrue(AutomaticQualityPolicy.TryDesktopThresholds(hz, out int lower, out int higher));
            Assert.AreEqual(expectedLower, lower);
            Assert.AreEqual(expectedHigher, higher);
        }

        [TestCase(0f)]
        [TestCase(float.NaN)]
        [TestCase(float.PositiveInfinity)]
        public void NoThresholdsWithoutValidRefresh(float hz)
        {
            Assert.IsFalse(AutomaticQualityPolicy.TryDesktopThresholds(hz, out _, out _));
        }

        [Test]
        public void SustainedLoadDropsAndRecoversOnlyToSelectedCeiling()
        {
            var policy = new AutomaticQualityPolicy();
            AutomaticQualityPolicy.TryDesktopThresholds(72, out int low, out int high);
            const int ceiling = 2;
            int level = ceiling;
            policy.Reset(0);
            for (int frame = 0; frame < 180; ++frame)
            {
                level = policy.Evaluate(frame / 60.0, level, ceiling, 60, low, high, 10, 30);
                if (frame < 69) Assert.AreEqual(2, level);
                if (frame == 69) Assert.AreEqual(1, level);
            }
            Assert.AreEqual(0, level);
            for (int frame = 0; frame < 40 * 72; ++frame)
            {
                level = policy.Evaluate(3 + frame / 72.0, level, ceiling, 72, low, high, 10, 30);
                if (frame < 720) Assert.AreEqual(0, level);
                Assert.LessOrEqual(level, ceiling);
            }
            Assert.AreEqual(ceiling, level);
        }
    }
}
