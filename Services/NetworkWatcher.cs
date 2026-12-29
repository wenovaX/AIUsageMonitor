namespace AIUsageMonitor.Services;

// The window dispatches all observations on the same thread as the refresh queue.
// A stale timer must never release work after a second link drop.
internal sealed class NetworkWatcher(Func<bool> connected, Action<TimeSpan, Action> schedule, Action<bool> setOffline)
{
    private int _generation;
    private bool _offline;
    private bool _pollPending;
    private bool _stopped;
    private bool _stabilizing;
    private Task? _pendingCheck;

    internal void Check()
    {
        if (_stopped) return;
        int generation = _generation;
        bool online = connected();
        if (generation == _generation) Observe(online);
    }

    // Stay on the UI dispatcher but let the window finish activation first.
    // A refresh joining the same turn must wait for the offline decision.
    internal Task CheckNextTurnAsync() =>
        _stopped ? Task.CompletedTask : _pendingCheck ??= CheckDeferredAsync();

    private async Task CheckDeferredAsync()
    {
        await Task.Yield();
        try { Check(); }
        finally { _pendingCheck = null; }
    }

    internal void Observe(bool online)
    {
        if (_stopped) return;
        if (!online)
        {
            _generation++;
            _stabilizing = false;
            if (_offline) return;
            _offline = true;
            setOffline(true);
            PollUntilOnline();
            return;
        }
        if (!_offline || _stabilizing) return;
        _stabilizing = true;
        int generation = _generation;
        schedule(TimeSpan.FromSeconds(3), () =>
        {
            if (generation != _generation) return;
            // A Windows probe may dispatch a disconnect or Stop before returning.
            // Don't reset a newer stabilization timer or resume a stale queue.
            bool stillOnline = connected();
            if (generation != _generation) return;
            _stabilizing = false;
            if (!stillOnline) return;
            _offline = false;
            setOffline(false);
        });
    }

    // OS events can be missed after sleep. Poll only while a queue is paused.
    private void PollUntilOnline()
    {
        if (_pollPending || _stopped || !_offline) return;
        _pollPending = true;
        schedule(TimeSpan.FromSeconds(30), () =>
        {
            _pollPending = false;
            if (_stopped || !_offline) return;
            Check();
            PollUntilOnline();
        });
    }

    internal void Stop()
    {
        _stopped = true;
        _generation++;
    }
}
