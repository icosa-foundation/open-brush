using System;

namespace TiltBrush
{
    internal enum MemorySignal { None, High, LowMemoryOrCritical }
    internal enum MemorySeverity { Unknown, Normal, Elevated, Warning, Critical }

    [Flags]
    internal enum MemoryReason
    {
        None = 0, PlanningBudget = 1, SystemLow = 2, UnityNotification = 4,
        StaleProcess = 8, StaleSystem = 16, BelowSystemThreshold = 32
    }

    // Instantaneous calibration result only. No acknowledgement, recovery or UI state.
    internal readonly struct MemoryAssessment
    {
        public readonly MemorySeverity Severity;
        public readonly MemoryReason Reasons;

        public MemoryAssessment(MemorySample sample, MemorySignal signal, double now)
        {
            var severity = MemorySeverity.Unknown;
            var reasons = MemoryReason.None;
            // Allow two process intervals and one Android system interval plus scheduling slack.
            const double maxAge = 2 * MemorySample.IntervalSeconds;
            if (now - sample.Time > maxAge)
            {
                reasons |= MemoryReason.StaleProcess;
            }
            else if (sample.BudgetFraction is double fraction)
            {
                reasons |= MemoryReason.PlanningBudget;
                severity = fraction >= 0.95 ? MemorySeverity.Critical :
                    fraction >= 0.85 ? MemorySeverity.Warning :
                    fraction >= 0.75 ? MemorySeverity.Elevated : MemorySeverity.Normal;
            }

            var system = sample.System;
            double systemMaxAge = sample.Metric == FootprintMetric.Pss
                ? SystemMemorySample.AndroidIntervalSeconds + maxAge : maxAge;
            if (system != null && now - system.Time > systemMaxAge)
            {
                reasons |= MemoryReason.StaleSystem;
            }
            else if (system != null)
            {
                // Absolute margin and commit bands still need device calibration.
                if (system.Margin < 0)
                {
                    reasons |= MemoryReason.BelowSystemThreshold;
                }
                if (system.LowMemory == true)
                {
                    reasons |= MemoryReason.SystemLow;
                    severity = MemorySeverity.Critical;
                }
            }

            if (severity == MemorySeverity.Normal &&
                (system?.LowMemory == null || system.Margin < 0 || reasons.HasFlag(MemoryReason.StaleSystem)))
            {
                severity = MemorySeverity.Unknown;
            }

            if (signal != MemorySignal.None)
            {
                reasons |= MemoryReason.UnityNotification;
                if (signal == MemorySignal.LowMemoryOrCritical) { severity = MemorySeverity.Critical; }
                else if (severity < MemorySeverity.Elevated) { severity = MemorySeverity.Elevated; }
            }
            Severity = severity;
            Reasons = reasons;
        }
    }
}
