using System;
using System.Diagnostics;

namespace TiltBrush
{
    internal enum FootprintMetric { Unknown, WorkingSet, Pss }

    internal interface IMemoryProvider : IDisposable
    {
        MemorySample Read(bool refreshSystem);
    }

    // All sizes are bytes. A missing field is unsupported or unavailable.
    internal sealed class MemorySample
    {
        public const double IntervalSeconds = 4;
        public static double Now => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;

        public readonly string Source;
        public readonly double Time = Now;
        public readonly FootprintMetric Metric;
        public readonly long? Footprint;
        public readonly long? PrivateCommit;
        public readonly long? PssBudget;
        public readonly SystemMemorySample System;
        public readonly string Error;

        public MemorySample(string source, FootprintMetric metric = FootprintMetric.Unknown,
            long? footprint = null, long? privateCommit = null, long? pssBudget = null,
            SystemMemorySample system = null, string error = null)
        {
            Source = source;
            Metric = metric;
            Footprint = footprint;
            PrivateCommit = privateCommit;
            PssBudget = pssBudget;
            System = system;
            Error = error;
        }

        public double? BudgetFraction => Metric == FootprintMetric.Pss && PssBudget > 0
            ? Footprint / (double?)PssBudget : null;
    }

    internal sealed class SystemMemorySample
    {
        public const double AndroidIntervalSeconds = 30;
        public readonly double Time = MemorySample.Now;
        public readonly long? Available;
        public readonly long? Total;
        public readonly long? Threshold;
        public readonly long? CommitRemaining;
        public readonly bool? LowMemory;
        public readonly string Error;
        public long? Margin => Available - Threshold;

        public SystemMemorySample(long? available = null, long? total = null, long? threshold = null,
            long? commitRemaining = null, bool? lowMemory = null, string error = null)
        {
            Available = available;
            Total = total;
            Threshold = threshold;
            CommitRemaining = commitRemaining;
            LowMemory = lowMemory;
            Error = error;
        }
    }
}
