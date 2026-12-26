namespace AIUsageMonitor.Services;

// Provider APIs report durations in seconds. Keep parsing and display thresholds in sync.
internal static class QuotaWindows
{
    internal const int FiveHourWindow = 5 * (int)TimeSpan.SecondsPerHour;
    internal const int WeeklyWindow = 7 * (int)TimeSpan.SecondsPerDay;
    internal const int ShortestMonth = 28 * (int)TimeSpan.SecondsPerDay;
    internal const int LongestMonth = 31 * (int)TimeSpan.SecondsPerDay;
    internal static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    internal static readonly TimeSpan ResetGrace = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan ResetSoonWindow = TimeSpan.FromHours(1);
    internal static readonly TimeSpan WeeklyPulse = TimeSpan.FromHours(12);
    internal static readonly TimeSpan MonthlyPulse = TimeSpan.FromDays(1);
}
