using NUnit.Framework;

namespace TiltBrush
{
    internal class TestMemoryAssessment
    {
        [Test]
        public void WarningEscalatesAfterDismissalAndRearmsOnlyAfterRecovery()
        {
            var state = new RamWarningState();
            void Read(int pss)
            {
                var sample = new MemorySample("test", FootprintMetric.Pss, pss, pssBudget: 100,
                    system: new SystemMemorySample(lowMemory: false));
                state.Observe(sample, MemorySignal.None, sample.Time);
            }
            Read(85);
            Assert.IsFalse(state.Active);
            Read(86);
            Assert.IsTrue(state.Pending);
            state.Presented();
            Read(90);
            Assert.IsFalse(state.Pending);
            Read(95);
            Assert.IsTrue(state.Pending);
            state.Presented();
            var failed = new MemorySample("failure", error: "unavailable");
            state.Observe(failed, MemorySignal.None, failed.Time);
            Assert.AreEqual(MemorySeverity.Critical, state.Severity);

            var clear = new MemorySample("test", FootprintMetric.Pss, 65, pssBudget: 100,
                system: new SystemMemorySample(lowMemory: false));
            state.Observe(clear, MemorySignal.None, clear.Time);
            state.Observe(clear, MemorySignal.None, clear.Time + 4);
            Assert.IsTrue(state.Active);
            state.Observe(clear, MemorySignal.None, clear.Time + 6);
            Assert.IsFalse(state.Active);
            var critical = new MemorySample("test", FootprintMetric.Pss, 95, pssBudget: 100);
            state.Observe(critical, MemorySignal.None, critical.Time + 7);
            Assert.IsTrue(state.Pending);
        }

        [Test]
        public void PredictionChecksReserveAndSystemHeadroomWithoutMixingMetrics()
        {
            var pss = new MemorySample("test", FootprintMetric.Pss, 700, pssBudget: 1000);
            Assert.IsFalse(RamWarningState.WouldExceed(pss, 149, 0));
            Assert.IsTrue(RamWarningState.WouldExceed(pss, 150, 0));
            Assert.IsTrue(RamWarningState.WouldExceed(pss, 100, 200));
            var windows = new MemorySample("test", FootprintMetric.WorkingSet, 950, pssBudget: 1000,
                system: new SystemMemorySample(commitRemaining: 200));
            Assert.IsFalse(RamWarningState.WouldExceed(windows, 100, 99));
            Assert.IsTrue(RamWarningState.WouldExceed(windows, 100, 100));
            var android = new MemorySample("test", system: new SystemMemorySample(500, threshold: 400));
            Assert.IsTrue(RamWarningState.WouldExceed(android, 100, 0));
        }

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
