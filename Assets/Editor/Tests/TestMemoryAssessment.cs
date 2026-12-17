using NUnit.Framework;

namespace TiltBrush
{
    internal class TestMemoryAssessment
    {
        [TestCase(749, MemorySeverity.Normal)]
        [TestCase(750, MemorySeverity.Elevated)]
        [TestCase(849, MemorySeverity.Elevated)]
        [TestCase(850, MemorySeverity.Warning)]
        [TestCase(949, MemorySeverity.Warning)]
        [TestCase(950, MemorySeverity.Critical)]
        public void PlanningBandsUseUnroundedPss(int bytes, MemorySeverity expected)
        {
            var sample = new MemorySample("test", FootprintMetric.Pss, bytes, pssBudget: 1000,
                system: new SystemMemorySample(lowMemory: false));
            var result = new MemoryAssessment(sample, MemorySignal.None, sample.Time);
            Assert.AreEqual(expected, result.Severity);
            Assert.AreEqual(MemoryReason.PlanningBudget, result.Reasons);
        }

        [Test]
        public void IncompatibleOrIncompleteReadingsAreUnknown()
        {
            var system = new SystemMemorySample(lowMemory: false);
            var workingSet = new MemorySample("test", FootprintMetric.WorkingSet, 99,
                pssBudget: 100, system: system);
            Assert.IsNull(workingSet.BudgetFraction);
            foreach (var sample in new[] {
                workingSet,
                new MemorySample("test", FootprintMetric.Pss, 99, system: system),
                new MemorySample("test", FootprintMetric.Pss, pssBudget: 100, system: system),
                new MemorySample("test", FootprintMetric.Pss, 10, pssBudget: 100)
            })
            {
                Assert.AreEqual(MemorySeverity.Unknown,
                    new MemoryAssessment(sample, MemorySignal.None, sample.Time).Severity);
            }
        }

        [Test]
        public void NegativeMarginSurvivesWithoutInventingAnAbsoluteWarningBand()
        {
            var system = new SystemMemorySample(available: 90, threshold: 100, lowMemory: false);
            var sample = new MemorySample("test", FootprintMetric.Pss, 10, pssBudget: 100, system: system);
            var result = new MemoryAssessment(sample, MemorySignal.None, sample.Time);
            Assert.AreEqual(-10L, system.Margin);
            Assert.AreEqual(MemorySeverity.Unknown, result.Severity);
            Assert.IsTrue(result.Reasons.HasFlag(MemoryReason.BelowSystemThreshold));
        }

        [Test]
        public void SystemPressureOutlastsProcessSampleAndExpiresIndependently()
        {
            var system = new SystemMemorySample(lowMemory: true);
            var sample = new MemorySample("test", FootprintMetric.Pss, 10, pssBudget: 100, system: system);
            double now = sample.Time + 2 * MemorySample.IntervalSeconds + 1;
            var result = new MemoryAssessment(sample, MemorySignal.High, now);
            Assert.AreEqual(MemorySeverity.Critical, result.Severity);
            Assert.AreEqual(MemoryReason.SystemLow | MemoryReason.StaleProcess |
                MemoryReason.UnityNotification, result.Reasons);

            now += SystemMemorySample.AndroidIntervalSeconds;
            var expired = new MemoryAssessment(sample, MemorySignal.None, now);
            Assert.AreEqual(MemorySeverity.Unknown, expired.Severity);
            Assert.AreEqual(MemoryReason.StaleProcess | MemoryReason.StaleSystem, expired.Reasons);
            Assert.AreEqual(MemorySeverity.Critical,
                new MemoryAssessment(sample, MemorySignal.LowMemoryOrCritical, now).Severity);
        }
    }
}
