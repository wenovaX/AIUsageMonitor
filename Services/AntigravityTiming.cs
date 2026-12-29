using System.Diagnostics;

namespace AIUsageMonitor.Services;

internal enum AgyStage { Auth, Context, Credits, Models, Profile, Cli, Usage, Apply }
internal enum AgyOutcome { NotRun, Ok, Skipped, Missing, Failed, Timeout, Canceled, Invalid, Mismatch, AuthRequired }

// One instance per attempt. Each concurrent operation owns a different slot.
// Read after the tasks have joined. A skipped stage is distinct from a fast one.
internal sealed class AntigravityTiming(int attempt)
{
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly long?[] _durations = new long?[(int)AgyStage.Apply + 1];

    internal int Attempt { get; } = attempt;
    internal bool Completed { get; set; }
    internal AgyOutcome Auth { get; set; }
    internal AgyOutcome Context { get; set; }
    internal AgyOutcome Models { get; set; }
    internal AgyOutcome Credits { get; set; }
    internal AgyOutcome Cli { get; set; }
    internal long TotalMs { get; private set; }

    // Called after both branches have drained, before waiting on the log writer.
    internal void Finish(bool canceled)
    {
        TotalMs = (long)Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        var interrupted = canceled ? AgyOutcome.Canceled : AgyOutcome.Failed;
        if (Auth == AgyOutcome.NotRun && this[AgyStage.Auth] >= 0) Auth = interrupted;
        if (Context == AgyOutcome.NotRun && this[AgyStage.Context] >= 0) Context = interrupted;
        if (Models == AgyOutcome.NotRun && this[AgyStage.Models] >= 0) Models = interrupted;
        if (Credits == AgyOutcome.NotRun && this[AgyStage.Credits] >= 0) Credits = interrupted;
        if (Cli == AgyOutcome.NotRun && this[AgyStage.Cli] >= 0) Cli = interrupted;
    }
    internal long this[AgyStage stage] => _durations[(int)stage] ?? -1;
    internal Measurement Measure(AgyStage stage) => new(this, stage);

    internal readonly struct Measurement(AntigravityTiming owner, AgyStage stage) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        public void Dispose() => owner._durations[(int)stage] =
            (long)Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
    }
}
