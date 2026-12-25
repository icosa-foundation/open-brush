namespace TiltBrush
{
    // One incident can escalate after acknowledgement. Only sustained recovery rearms it.
    internal sealed class RamWarningState
    {
        internal const double FreshSeconds = 2 * MemorySample.IntervalSeconds;
        const double RecoverySeconds = 5;
        double? m_RecoveryStart;
        double m_LastTime = double.NegativeInfinity;
        MemorySeverity m_Previous;
        MemorySeverity m_Shown;
        public readonly long ReserveBytes;
        public RamWarningState(int reserveMiB = 0)
        {
            ReserveBytes = System.Math.Max(0, reserveMiB) * 1048576L;
        }

        public static bool WouldExceed(MemorySample sample, long growth, long reserve)
        {
            if (sample.System?.LowMemory == true || sample.System?.Margin - growth <= reserve ||
                sample.System?.CommitRemaining - growth <= reserve) { return true; }
            if (!sample.BudgetFraction.HasValue) { return false; }
            long remaining = sample.PssBudget.Value - sample.Footprint.Value - growth;
            return remaining <= reserve || remaining <= sample.PssBudget.Value * 0.15;
        }
        public MemorySeverity Severity { get; private set; }
        public bool Active => Severity >= MemorySeverity.Warning;
        public bool Pending => Active && Severity > m_Shown;
        public bool Confirmed { get; private set; }
        public void Presented()
        {
            if (Severity > m_Shown) { m_Shown = Severity; }
        }

        public void Observe(MemorySample sample, MemorySignal signal, double now)
        {
            if (now - m_LastTime > FreshSeconds)
            {
                m_Previous = MemorySeverity.Unknown;
                m_RecoveryStart = null;
            }
            m_LastTime = now;
            var reading = new MemoryAssessment(sample, signal, now);
            var level = reading.Severity;
            bool fresh = now - sample.Time <= FreshSeconds;
            if (fresh && level < MemorySeverity.Warning && ReserveBytes > 0 &&
                (sample.BudgetFraction.HasValue && sample.PssBudget - sample.Footprint <= ReserveBytes ||
                 !reading.Reasons.HasFlag(MemoryReason.StaleSystem) &&
                 (sample.System?.Margin <= ReserveBytes || sample.System?.CommitRemaining <= ReserveBytes)))
            {
                level = MemorySeverity.Warning;
            }
            bool clearSystem = fresh && sample.System?.LowMemory == false &&
                !(sample.System.Margin < 0) && !reading.Reasons.HasFlag(MemoryReason.StaleSystem);
            // A negative OS margin is pressure even on a device without a process budget.
            if (reading.Reasons.HasFlag(MemoryReason.BelowSystemThreshold) &&
                level < MemorySeverity.Warning) { level = MemorySeverity.Warning; }

            if (level > Severity)
            {
                m_RecoveryStart = null;
                if (level != MemorySeverity.Warning || m_Previous >= MemorySeverity.Warning)
                {
                    Severity = level;
                }
                else { Severity = MemorySeverity.Elevated; }
            }
            else if (level < Severity)
            {
                double exit = Severity == MemorySeverity.Critical ? 0.90 :
                    Severity == MemorySeverity.Warning ? 0.80 : 0.70;
                bool below = sample.PssBudget == null || sample.BudgetFraction < exit;
                bool notificationsOnly = sample.Source == "Unity only" && signal == MemorySignal.None;
                if ((!clearSystem && !notificationsOnly) || !below)
                {
                    m_RecoveryStart = null;
                }
                else
                {
                    m_RecoveryStart ??= now;
                    if (now - m_RecoveryStart.Value >= RecoverySeconds)
                    {
                        Severity = level;
                        if (sample.BudgetFraction >= 0.80 && Severity < MemorySeverity.Warning)
                        {
                            Severity = MemorySeverity.Warning;
                        }
                        else if (sample.BudgetFraction >= 0.70 && Severity < MemorySeverity.Elevated)
                        {
                            Severity = MemorySeverity.Elevated;
                        }
                        if (!Active) { m_Shown = MemorySeverity.Unknown; }
                        m_RecoveryStart = null;
                    }
                }
            }
            else { m_RecoveryStart = null; }
            m_Previous = level;
            Confirmed = level >= MemorySeverity.Warning;
        }
    }
}
