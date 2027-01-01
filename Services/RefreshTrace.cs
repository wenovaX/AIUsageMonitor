using System.Diagnostics;

namespace AIUsageMonitor.Services;

// Only accepted commands are classified. Never retain key events, text, or account identifiers.
internal enum RefreshSource
{
    Unspecified, F5, CtrlR, Shortcut, Toolbar, Detail, CardMenu, TripleClick, ResetDue,
    Tray, MenuBar, Settings, Scheduled, ResetTimer, Initial, TerminalExit
}

internal enum RefreshOutcome { Success, Failed, Canceled, Busy, Skipped }

// A process-local number joins feedback and completion even when requests overlap.
internal readonly struct RefreshTrace
{
    private static int _next;
    private readonly long _start;
    internal int Id { get; }
    internal RefreshSource Source { get; }
    internal double ElapsedMs => Stopwatch.GetElapsedTime(_start).TotalMilliseconds;

    private RefreshTrace(RefreshSource source)
    {
        _start = Stopwatch.GetTimestamp();
        Source = source;
        Id = Interlocked.Increment(ref _next);
    }

    internal static RefreshTrace Start(RefreshSource source)
    {
#if WINDOWS
        return new(source);
#else
        // Only Windows writes the session diagnostics file.
        return default;
#endif
    }
}
