using AIUsageMonitor.Services;
using AccountKey = (AIUsageMonitor.Services.AiProvider Provider, string Id);

namespace AIUsageMonitor.Views;

internal enum DetailFeedback { None, Queued, Running, Success, Failure, Clear }

internal sealed class DetailRefreshState
{
    private RefreshPhase _phase = RefreshPhase.Idle;

    internal void Reset() => _phase = RefreshPhase.Idle;

    // Snapshots restore an in-progress refresh on open. Only an actual completion
    // event can confirm success; an idle snapshot may also follow cancellation.
    internal DetailFeedback Update(AccountKey? selected, AccountKey? presented, AccountKey source,
        bool running, bool queued, bool? failed = null, bool canceled = false, bool redraw = false)
    {
        if (selected != source || presented != source) return DetailFeedback.None;

        var previous = _phase;
        _phase = running ? RefreshPhase.Running : queued ? RefreshPhase.Queued : RefreshPhase.Idle;
        if (previous == _phase && (!redraw || _phase == RefreshPhase.Idle)) return DetailFeedback.None;
        if (_phase == RefreshPhase.Running) return DetailFeedback.Running;
        if (_phase == RefreshPhase.Queued) return DetailFeedback.Queued;
        if (canceled || previous != RefreshPhase.Running || !failed.HasValue) return DetailFeedback.Clear;
        return failed.Value ? DetailFeedback.Failure : DetailFeedback.Success;
    }
}
